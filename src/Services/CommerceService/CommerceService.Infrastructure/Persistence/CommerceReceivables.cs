using System.Security.Cryptography;
using System.Text;
using His.Hope.CommerceService.Application.Organizations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public static class CommerceReceivableKinds
{
    /// <summary>Debit: the company owes the order amount (written when the order ships).</summary>
    public const string Invoice = "invoice";
    /// <summary>Credit: money received.</summary>
    public const string Payment = "payment";
    /// <summary>Credit: returns, discounts after invoicing.</summary>
    public const string CreditNote = "credit_note";
    /// <summary>Opening balance from MISA, corrections (either sign).</summary>
    public const string Adjustment = "adjustment";

    public static readonly IReadOnlySet<string> OperatorKinds = new HashSet<string>(StringComparer.Ordinal) { Payment, CreditNote, Adjustment };
}

/// <summary>
/// One line of a buyer company's receivables ledger (section 7a of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md).
/// Append-only. Sign as in MISA's "Công nợ" column: positive = the company owes, negative = paid / prepaid.
/// </summary>
public sealed class CommerceReceivableEntryEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid OrganizationId { get; set; }
    public string Kind { get; set; } = "";
    public Guid? OrderId { get; set; }
    /// <summary>Idempotency and traceability: invoice number, bank reference, payment id.</summary>
    public string Reference { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public string RecordedBy { get; set; } = "";
    /// <summary>system, operator or accounting_sync.</summary>
    public string Source { get; set; } = "system";
    public string Note { get; set; } = "";
}

public sealed record CommerceReceivableEntryView(
    Guid Id, string Kind, Guid? OrderId, string Reference, decimal Amount, string Currency,
    DateTimeOffset OccurredAt, DateTimeOffset? DueAt, string RecordedBy, string Source, string Note);

/// <summary>Where a company stands: ledger balance, what is overdue, orders not yet invoiced, and the limit.</summary>
public sealed record CommerceCreditPosition(
    decimal Balance,
    decimal Overdue,
    decimal UninvoicedOrders,
    decimal Exposure,
    decimal? CreditLimit,
    string PaymentTerms,
    IReadOnlyDictionary<string, decimal> Aging)
{
    public decimal? Available => CreditLimit is { } limit ? limit - Exposure : null;
}

internal static class CommerceReceivablesModel
{
    public static void Configure(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<CommerceReceivableEntryEntity>(entity =>
        {
            entity.ToTable("commerce_receivable_entries");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Reference).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Amount).HasPrecision(18, 4);
            entity.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            entity.Property(x => x.RecordedBy).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Source).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Note).HasMaxLength(500).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.OrganizationId, x.OccurredAt });
            // A system or sync event is written once, however often it is delivered.
            entity.HasIndex(x => new { x.TenantKey, x.Source, x.Kind, x.Reference }).IsUnique().HasFilter("\"Reference\" <> ''");
        });
}

/// <summary>
/// Credit gate: a company on deferred terms whose exposure plus the new order exceeds the credit limit, or
/// which has anything overdue, gets the order into "credit_review" for a Nacoms operator.
/// Runs inside the order transaction, under a per-company advisory lock, so two orders cannot both slip
/// under the limit.
/// </summary>
public static class CommerceCreditGate
{
    /// <summary>Order states that count towards exposure until invoiced (or cancelled).</summary>
    public static readonly string[] OpenStatuses = ["pending_approval", "credit_review", "pending", "confirmed", "shipped"];

    public static long LockKey(string tenantKey, Guid organizationId) =>
        BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"his-hope:commerce-credit|{tenantKey}|{organizationId:D}")), 0);

    /// <returns>True when the order must wait for a credit review.</returns>
    public static async Task<bool> NeedsReviewAsync(
        CommerceDbContext db, string tenantKey, Guid organizationId, decimal orderTotal, Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [LockKey(tenantKey, organizationId)], cancellationToken);
        var organization = await db.BuyerOrganizations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == organizationId && x.TenantKey == tenantKey, cancellationToken);
        if (organization is null || !BuyerPaymentTerms.IsDeferred(organization.PaymentTerms))
            return false;
        var position = await PositionAsync(db, tenantKey, organization, now, excludeOrderId: orderId, cancellationToken);
        return position.Overdue > 0 || organization.CreditLimit is not { } limit || position.Exposure + orderTotal > limit;
    }

    public static async Task<CommerceCreditPosition> PositionAsync(
        CommerceDbContext db, string tenantKey, CommerceBuyerOrganizationEntity organization, DateTimeOffset now, Guid? excludeOrderId, CancellationToken cancellationToken)
    {
        var entries = await db.ReceivableEntries.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.OrganizationId == organization.Id)
            .Select(x => new { x.Kind, x.Amount, x.DueAt, x.OccurredAt, x.OrderId })
            .ToListAsync(cancellationToken);
        var invoiced = entries.Where(x => x.Kind == CommerceReceivableKinds.Invoice && x.OrderId != null).Select(x => x.OrderId!.Value).ToHashSet();
        var uninvoiced = await db.Orders.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.OrganizationId == organization.Id && OpenStatuses.Contains(x.Status) &&
                        (excludeOrderId == null || x.Id != excludeOrderId))
            .Select(x => new { x.Id, x.TotalAmount })
            .ToListAsync(cancellationToken);
        var uninvoicedTotal = uninvoiced.Where(x => !invoiced.Contains(x.Id)).Sum(x => x.TotalAmount);
        var balance = entries.Sum(x => x.Amount);

        // FIFO: credits pay the oldest debits first; whatever stays unpaid past its due date is overdue.
        var credit = -entries.Where(x => x.Amount < 0).Sum(x => x.Amount);
        var overdue = 0m;
        var aging = new Dictionary<string, decimal> { ["current"] = 0, ["1-30"] = 0, ["31-60"] = 0, [">60"] = 0 };
        foreach (var debit in entries.Where(x => x.Amount > 0).OrderBy(x => x.DueAt ?? x.OccurredAt))
        {
            var unpaid = debit.Amount - Math.Min(credit, debit.Amount);
            credit = Math.Max(0, credit - debit.Amount);
            if (unpaid <= 0) continue;
            var due = debit.DueAt ?? debit.OccurredAt;
            var daysLate = (now - due).TotalDays;
            if (daysLate > 0) overdue += unpaid;
            aging[daysLate <= 0 ? "current" : daysLate <= 30 ? "1-30" : daysLate <= 60 ? "31-60" : ">60"] += unpaid;
        }

        return new CommerceCreditPosition(balance, overdue, uninvoicedTotal, balance + uninvoicedTotal, organization.CreditLimit, organization.PaymentTerms, aging);
    }

    /// <summary>Debits the company for a shipped order (once per order).</summary>
    public static async Task AddInvoiceForShippedOrderAsync(CommerceDbContext db, CommerceOrderEntity order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (order.OrganizationId is not { } organizationId) return;
        var reference = $"order:{order.Id:D}";
        if (await db.ReceivableEntries.AnyAsync(x => x.TenantKey == order.TenantKey && x.Source == "system" && x.Kind == CommerceReceivableKinds.Invoice && x.Reference == reference, cancellationToken))
            return;
        var terms = await db.BuyerOrganizations.AsNoTracking()
            .Where(x => x.Id == organizationId && x.TenantKey == order.TenantKey).Select(x => x.PaymentTerms).SingleOrDefaultAsync(cancellationToken) ?? BuyerPaymentTerms.Prepaid;
        db.ReceivableEntries.Add(new CommerceReceivableEntryEntity
        {
            Id = Guid.NewGuid(), TenantKey = order.TenantKey, OrganizationId = organizationId, Kind = CommerceReceivableKinds.Invoice,
            OrderId = order.Id, Reference = reference, Amount = order.TotalAmount, Currency = order.Currency, OccurredAt = now,
            DueAt = now.AddDays(BuyerPaymentTerms.DueDays(terms)), RecordedBy = CommerceAuditContext.Actor, Source = "system",
        });
    }
}

public sealed class CommerceReceivablesStore(IDbContextFactory<CommerceDbContext> dbFactory)
{
    public async Task<CommerceCreditPosition?> PositionAsync(string tenantKey, Guid organizationId, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var organization = await db.BuyerOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == organizationId && x.TenantKey == tenantKey, cancellationToken);
        return organization is null ? null : await CommerceCreditGate.PositionAsync(db, tenantKey, organization, DateTimeOffset.UtcNow, null, cancellationToken);
    }

    public async Task<IReadOnlyList<CommerceReceivableEntryView>> ListAsync(string tenantKey, Guid organizationId, int skip, int take, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ReceivableEntries.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.OrganizationId == organizationId)
            .OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id)
            .Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 501))
            .Select(x => new CommerceReceivableEntryView(x.Id, x.Kind, x.OrderId, x.Reference, x.Amount, x.Currency, x.OccurredAt, x.DueAt, x.RecordedBy, x.Source, x.Note))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Records a ledger line; a line with the same (source, kind, reference) is not written twice. Returns
    /// null when the company does not exist.
    /// </summary>
    public async Task<CommerceReceivableEntryView?> RecordAsync(
        string tenantKey, Guid organizationId, string kind, decimal amount, string reference, string note, string source,
        DateTimeOffset occurredAt, Guid? orderId = null, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var currency = await db.BuyerOrganizations.AsNoTracking()
                .Where(x => x.Id == organizationId && x.TenantKey == tenantKey).Select(x => x.Currency).SingleOrDefaultAsync(cancellationToken);
            if (currency is null) return null;
            reference = reference.Trim();
            if (reference.Length > 0)
            {
                var existing = await db.ReceivableEntries.AsNoTracking().SingleOrDefaultAsync(
                    x => x.TenantKey == tenantKey && x.Source == source && x.Kind == kind && x.Reference == reference, cancellationToken);
                if (existing is not null) return ToView(existing);
            }
            var entry = new CommerceReceivableEntryEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenantKey, OrganizationId = organizationId, Kind = kind, OrderId = orderId,
                Reference = reference, Amount = amount, Currency = currency, OccurredAt = occurredAt, RecordedBy = CommerceAuditContext.Actor,
                Source = source, Note = note.Trim(),
            };
            db.ReceivableEntries.Add(entry);
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", organizationId.ToString("D"), "receivable." + kind,
                [new CommerceAuditChange("amount", null, amount), new CommerceAuditChange("reference", null, reference), new CommerceAuditChange("note", null, entry.Note)],
                cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToView(entry);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                await using var verify = await dbFactory.CreateDbContextAsync(cancellationToken);
                var winner = await verify.ReceivableEntries.AsNoTracking().SingleAsync(
                    x => x.TenantKey == tenantKey && x.Source == source && x.Kind == kind && x.Reference == reference, cancellationToken);
                return ToView(winner);
            }
        });
    }

    /// <summary>Credits the company with a captured payment of one of its orders (idempotent per payment id).</summary>
    public async Task RecordCapturedPaymentAsync(string tenantKey, Guid orderId, string paymentId, decimal amount, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var organizationId = await db.Orders.AsNoTracking().Where(x => x.Id == orderId && x.TenantKey == tenantKey).Select(x => x.OrganizationId).SingleOrDefaultAsync(cancellationToken);
        if (organizationId is null) return;
        await RecordAsync(tenantKey, organizationId.Value, CommerceReceivableKinds.Payment, -Math.Abs(amount), $"payment:{paymentId}", "", "system",
            DateTimeOffset.UtcNow, orderId, cancellationToken);
    }

    private static CommerceReceivableEntryView ToView(CommerceReceivableEntryEntity x) =>
        new(x.Id, x.Kind, x.OrderId, x.Reference, x.Amount, x.Currency, x.OccurredAt, x.DueAt, x.RecordedBy, x.Source, x.Note);
}
