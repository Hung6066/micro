using System.Globalization;
using System.Text.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.CommerceService.Application.Accounting;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Infrastructure.Accounting;

public static class MisaTargets
{
    public const string Amis = "amis";
    public const string MeInvoice = "meinvoice";
}

public static class MisaSyncKinds
{
    public const string Customer = "customer";
    public const string Sale = "sale";
    public const string Receipt = "receipt";
    public const string Invoice = "invoice";
}

public static class MisaSyncStatuses
{
    /// <summary>Waiting to be sent (or to be retried).</summary>
    public const string Pending = "pending";
    /// <summary>AMIS queued it; waiting for the callback.</summary>
    public const string Sent = "sent";
    public const string Done = "done";
    /// <summary>Needs a person: wrong data or mapping, or retries exhausted.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// One document Commerce owes MISA (an AMIS customer, sales voucher or receipt, or a meInvoice invoice). Its id is the
/// <c>org_refid</c> / <c>RefID</c> MISA keys on, so a retry never creates a second document. Never deleted.
/// </summary>
public sealed class CommerceMisaSyncItemEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string Target { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>What it comes from: order id, receivable entry id or buyer organization id.</summary>
    public string SourceKey { get; set; } = "";
    public string Status { get; set; } = MisaSyncStatuses.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset DocumentDate { get; set; }
    /// <summary>Number shown to the accountant (BH-…, PT-…, customer code).</summary>
    public string DocumentNo { get; set; } = "";
    public decimal Amount { get; set; }
    public string LastError { get; set; } = "";
    /// <summary>meInvoice: series and number issued and the TransactionID (mã tra cứu).</summary>
    public string ExternalRef { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

/// <summary>Which AMIS item a Commerce SKU books to, with the item's unit, type, warehouse and revenue account.</summary>
public sealed class CommerceMisaItemMappingEntity
{
    public string TenantKey { get; set; } = "";
    public string Sku { get; set; } = "";
    public string ItemCode { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string UnitName { get; set; } = "";
    public string StockCode { get; set; } = "";
    /// <summary>AMIS inventory_item_type: 0 goods, 1 finished product, 2 service.</summary>
    public int ItemType { get; set; } = 1;
    public string SaleAccount { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal static class CommerceMisaModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CommerceMisaSyncItemEntity>(entity =>
        {
            entity.ToTable("commerce_misa_sync_items");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Target).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            entity.Property(x => x.SourceKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.DocumentNo).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Amount).HasPrecision(18, 4);
            entity.Property(x => x.LastError).HasMaxLength(1000).IsRequired();
            entity.Property(x => x.ExternalRef).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.Target, x.Kind, x.SourceKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantKey, x.Status, x.NextAttemptAt });
        });
        modelBuilder.Entity<CommerceMisaItemMappingEntity>(entity =>
        {
            entity.ToTable("commerce_misa_item_mappings");
            entity.HasKey(x => new { x.TenantKey, x.Sku });
            entity.Property(x => x.TenantKey).HasMaxLength(100);
            entity.Property(x => x.Sku).HasMaxLength(100);
            entity.Property(x => x.ItemCode).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ItemName).HasMaxLength(500).IsRequired();
            entity.Property(x => x.UnitName).HasMaxLength(50).IsRequired();
            entity.Property(x => x.StockCode).HasMaxLength(50).IsRequired();
            entity.Property(x => x.SaleAccount).HasMaxLength(20).IsRequired();
            entity.Property(x => x.UpdatedBy).HasMaxLength(200).IsRequired();
        });
    }
}

public sealed record CommerceMisaSyncView(
    Guid Id, string Target, string Kind, string SourceKey, string Status, int Attempts, DateTimeOffset NextAttemptAt,
    DateTimeOffset DocumentDate, string DocumentNo, decimal Amount, string LastError, string ExternalRef,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? SentAt);

public sealed record CommerceMisaMappingView(
    string Sku, string ProductName, bool Active, string ItemCode, string ItemName, string UnitName, string StockCode, int ItemType, string SaleAccount);

public sealed record MisaAmisItem(string Code, string Name, string UnitName, int ItemType, string SaleAccount, string StockCode);

public sealed record CommerceMisaMappingInput(string ItemCode, string ItemName, string UnitName, string StockCode, int ItemType, string SaleAccount);

/// <summary>A document's outcome reported by AMIS on the callback (or by the error list).</summary>
public sealed record MisaCallbackResult(Guid OrgRefId, bool Success, string ErrorCode, string ErrorMessage);

/// <summary>
/// The MISA sync: finds what is owed to MISA (shipped orders, received payments), sends it in order (a customer before
/// its first voucher) and records each outcome. Sends are single-flight across replicas (a Postgres advisory lock per
/// target), which also keeps meInvoice's per-series order. Data problems (an unmapped SKU, a missing shipping item)
/// stop that document with a readable error; transient ones are retried with back-off.
/// </summary>
public sealed class CommerceMisaSync(
    IDbContextFactory<CommerceDbContext> dbFactory,
    IOptionsMonitor<CommerceMisaOptions> options,
    MisaAmisClient amis,
    MeInvoiceClient meInvoice,
    TimeProvider clock,
    ILogger<CommerceMisaSync> logger)
{
    private const long AmisLockKey = 0x4D495341_414D4953; // "MISAAMIS"
    private const long MeInvoiceLockKey = 0x4D495341_4D45494E; // "MISAMEIN"
    private const int MaxAttempts = 8;

    private CommerceMisaOptions Settings => options.CurrentValue;

    public static string OrderNo(Guid orderId) => "BH-" + orderId.ToString("N")[..8].ToUpperInvariant();

    /// <summary>One pass: enqueue new work, then send what is due. Returns how many documents were handled.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var settings = Settings;
        if (!settings.Enabled || settings.SyncFrom is null || string.IsNullOrWhiteSpace(settings.TenantKey)) return 0;
        var tenant = settings.TenantKey.Trim();
        using var scope = HisHopeTenantScope.Begin(tenant);
        await EnqueueAsync(tenant, settings.SyncFrom.Value, ct);
        var handled = 0;
        if (settings.Amis.Configured) handled += await SendAsync(tenant, MisaTargets.Amis, AmisLockKey, ct);
        if (settings.MeInvoice.Configured) handled += await SendAsync(tenant, MisaTargets.MeInvoice, MeInvoiceLockKey, ct);
        return handled;
    }

    /// <summary>Adds sync items for shipped orders and received payments since <paramref name="from"/> (idempotent).</summary>
    public async Task EnqueueAsync(string tenant, DateTimeOffset from, CancellationToken ct)
    {
        var settings = Settings;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var known = await db.MisaSyncItems.AsNoTracking()
            .Where(x => x.TenantKey == tenant && x.CreatedAt >= from.AddDays(-1))
            .Select(x => x.Target + "|" + x.Kind + "|" + x.SourceKey)
            .ToListAsync(ct);
        var seen = known.ToHashSet(StringComparer.Ordinal);
        var added = new List<CommerceMisaSyncItemEntity>();

        void Add(string target, string kind, string source, DateTimeOffset date, string number, decimal amount)
        {
            if (!seen.Add(target + "|" + kind + "|" + source)) return;
            added.Add(new CommerceMisaSyncItemEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, Target = target, Kind = kind, SourceKey = source, Status = MisaSyncStatuses.Pending,
                NextAttemptAt = now, DocumentDate = date, DocumentNo = number, Amount = amount, CreatedAt = now, UpdatedAt = now,
            });
        }

        var shipped = await db.Orders.AsNoTracking()
            .Where(x => x.TenantKey == tenant && x.Status == "shipped" && x.CreatedAt >= from)
            .Select(x => new { x.Id, x.OrganizationId, x.TotalAmount, x.FulfillmentUpdatedAt, x.CreatedAt })
            .ToListAsync(ct);
        if (shipped.Count > 0)
        {
            var ids = shipped.Select(x => x.Id).ToArray();
            var invoicedAt = await db.ReceivableEntries.AsNoTracking()
                .Where(x => x.TenantKey == tenant && x.Kind == CommerceReceivableKinds.Invoice && x.OrderId != null && ids.Contains(x.OrderId.Value))
                .Select(x => new { OrderId = x.OrderId!.Value, x.OccurredAt })
                .ToDictionaryAsync(x => x.OrderId, x => x.OccurredAt, ct);
            foreach (var order in shipped)
            {
                var date = invoicedAt.TryGetValue(order.Id, out var at) ? at : order.FulfillmentUpdatedAt ?? now;
                var company = order.OrganizationId is not null;
                if (settings.Amis.Enabled && (company || !string.IsNullOrWhiteSpace(settings.Amis.RetailCustomerCode)))
                    Add(MisaTargets.Amis, MisaSyncKinds.Sale, order.Id.ToString("D"), date, OrderNo(order.Id), order.TotalAmount);
                if (settings.MeInvoice.Enabled && (company || settings.MeInvoice.IncludePersonalOrders))
                    Add(MisaTargets.MeInvoice, MisaSyncKinds.Invoice, order.Id.ToString("D"), date, OrderNo(order.Id), order.TotalAmount);
            }
        }

        if (settings.Amis.Enabled)
        {
            var payments = await db.ReceivableEntries.AsNoTracking()
                .Where(x => x.TenantKey == tenant && x.Kind == CommerceReceivableKinds.Payment && x.Source != "accounting_sync" && x.OccurredAt >= from)
                .Select(x => new { x.Id, x.OccurredAt, x.Amount, x.Reference })
                .ToListAsync(ct);
            foreach (var payment in payments)
                Add(MisaTargets.Amis, MisaSyncKinds.Receipt, payment.Id.ToString("D"), payment.OccurredAt,
                    "PT-" + payment.Id.ToString("N")[..8].ToUpperInvariant(), Math.Abs(payment.Amount));
        }

        if (added.Count == 0) return;
        db.MisaSyncItems.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another replica enqueued the same documents first; the next pass sees them.
        }
    }

    private async Task<int> SendAsync(string tenant, string target, long lockKey, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // One sender per target across replicas, held for this pass (released with the transaction).
            var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({lockKey}) AS \"Value\"").SingleAsync(ct);
            if (!locked) return 0;
            var now = clock.GetUtcNow();
            var due = await db.MisaSyncItems
                .Where(x => x.TenantKey == tenant && x.Target == target && x.Status == MisaSyncStatuses.Pending && x.NextAttemptAt <= now)
                .OrderBy(x => x.Kind == MisaSyncKinds.Customer ? 0 : 1).ThenBy(x => x.DocumentDate).ThenBy(x => x.CreatedAt)
                .Take(25)
                .ToListAsync(ct);
            foreach (var item in due)
            {
                try
                {
                    if (target == MisaTargets.Amis) await SendAmisAsync(db, item, ct);
                    else await SendInvoiceAsync(db, item, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "MISA {Target} {Kind} {Source} failed", item.Target, item.Kind, item.SourceKey);
                    Retry(item, "Exception", ex.GetType().Name);
                }
                item.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }

            if (target == MisaTargets.Amis) await ReconcileAmisErrorsAsync(db, tenant, ct);
            await transaction.CommitAsync(ct);
            return due.Count;
        });
    }

    private async Task SendAmisAsync(CommerceDbContext db, CommerceMisaSyncItemEntity item, CancellationToken ct)
    {
        var amisSettings = Settings.Amis;
        var branch = await BranchAsync(ct);
        if (branch is null) { Retry(item, "BranchUnknown", "AMIS branch (BranchId) is not set and could not be read from AMIS."); return; }

        if (item.Kind == MisaSyncKinds.Customer)
        {
            var organization = await db.BuyerOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == Guid.Parse(item.SourceKey) && x.TenantKey == item.TenantKey, ct);
            if (organization is null) { Fail(item, "SourceMissing", "Company not found."); return; }
            var buyer = await CompanyBuyerAsync(db, organization, ct);
            var pushed = await amis.SaveDictionaryAsync([MisaDocuments.AmisCustomer(item.Id, buyer, branch.Value, person: false)], ct);
            Sent(item, pushed);
            return;
        }

        if (item.Kind == MisaSyncKinds.Sale)
        {
            var (sale, problem) = await SaleAsync(db, item, forAmis: true, ct);
            if (sale is null) { Fail(item, problem.Code, problem.Message); return; }
            if (!await CustomerReadyAsync(db, item, sale.Buyer.CustomerCode, ct)) return;
            var pushed = await amis.SaveVouchersAsync([MisaDocuments.AmisSalesVoucher(sale, branch.Value, amisSettings.Accounts, amisSettings.SaleWithOutward)], ct);
            Sent(item, pushed);
            return;
        }

        if (item.Kind == MisaSyncKinds.Receipt)
        {
            var entry = await db.ReceivableEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == Guid.Parse(item.SourceKey) && x.TenantKey == item.TenantKey, ct);
            if (entry is null) { Fail(item, "SourceMissing", "Payment not found."); return; }
            var organization = await db.BuyerOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == entry.OrganizationId && x.TenantKey == item.TenantKey, ct);
            if (organization is null) { Fail(item, "SourceMissing", "Company not found."); return; }
            var buyer = await CompanyBuyerAsync(db, organization, ct);
            if (!await CustomerReadyAsync(db, item, buyer.CustomerCode, ct)) return;
            var cash = entry.OrderId is { } orderId &&
                       await db.Orders.AsNoTracking().AnyAsync(x => x.Id == orderId && x.TenantKey == item.TenantKey && x.PaymentMethod == "cod", ct);
            var memo = string.IsNullOrWhiteSpace(entry.Note)
                ? entry.OrderId is { } paid ? $"Thu tiền đơn {OrderNo(paid)}" : "Thu tiền khách hàng"
                : entry.Note;
            var receipt = new MisaReceipt(item.Id, item.DocumentNo, DateOnly.FromDateTime(Local(entry.OccurredAt)), buyer, Math.Abs(entry.Amount), cash, memo);
            var pushed = await amis.SaveVouchersAsync([MisaDocuments.AmisReceipt(receipt, branch.Value, amisSettings.Accounts, amisSettings.BankAccountNumber)], ct);
            Sent(item, pushed);
            return;
        }

        Fail(item, "UnknownKind", item.Kind);
    }

    private async Task SendInvoiceAsync(CommerceDbContext db, CommerceMisaSyncItemEntity item, CancellationToken ct)
    {
        var settings = Settings.MeInvoice;
        var (sale, problem) = await SaleAsync(db, item, forAmis: false, ct);
        if (sale is null) { Fail(item, problem.Code, problem.Message); return; }
        item.Attempts++;
        item.SentAt = clock.GetUtcNow();
        var (issued, result) = await meInvoice.PublishAsync(
            MisaDocuments.MeInvoice(sale, settings.InvSeries.Trim(), settings.InvTemplateNo.Trim(), settings.SendEmail), item.Id.ToString("D"), ct);
        if (issued is not null)
        {
            item.Status = MisaSyncStatuses.Done;
            item.LastError = "";
            item.ExternalRef = $"{issued.InvSeries} {issued.InvNo} | {issued.TransactionId}".Trim();
            return;
        }
        // Retry what MISA says is transient; anything about the data waits for a person.
        if (result.ErrorCode is "SystemError" or "TooManyRequests" or "Unreachable" or "InvoiceDuplicated" or "InvoiceNumberNotCotinuous"
            or "UnAuthorize" or "InvalidTokenCode" or "TokenExpiredCode" || result.ErrorCode.StartsWith("Http5", StringComparison.Ordinal))
            Retry(item, result.ErrorCode, result.ErrorMessage, countAttempt: false);
        else
            Fail(item, result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>The sale of a shipped order, priced as the buyer paid and booked to the mapped AMIS items.</summary>
    private async Task<(MisaSale? Sale, (string Code, string Message) Problem)> SaleAsync(
        CommerceDbContext db, CommerceMisaSyncItemEntity item, bool forAmis, CancellationToken ct)
    {
        var orderId = Guid.Parse(item.SourceKey);
        var order = await db.Orders.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == orderId && x.TenantKey == item.TenantKey, ct);
        if (order is null) return (null, ("SourceMissing", "Order not found."));
        var skus = order.Lines.Select(x => x.Sku).Distinct().ToArray();
        var mappings = await db.MisaItemMappings.AsNoTracking().Where(x => x.TenantKey == item.TenantKey && skus.Contains(x.Sku)).ToDictionaryAsync(x => x.Sku, ct);
        var missing = skus.Where(sku => !mappings.ContainsKey(sku) || string.IsNullOrWhiteSpace(mappings[sku].ItemCode)).ToArray();
        if (missing.Length > 0) return (null, ("ItemNotMapped", "Chưa gắn mã hàng MISA cho SKU: " + string.Join(", ", missing)));

        var amisSettings = Settings.Amis;
        var lines = order.Lines.OrderBy(x => x.Sku).Select(line =>
        {
            var mapping = mappings[line.Sku];
            return new MisaSoldLine(mapping.ItemCode, string.IsNullOrWhiteSpace(mapping.ItemName) ? line.Name : mapping.ItemName,
                string.IsNullOrWhiteSpace(mapping.UnitName) ? line.Uom : mapping.UnitName,
                string.IsNullOrWhiteSpace(mapping.StockCode) ? amisSettings.DefaultStockCode : mapping.StockCode,
                mapping.ItemType, mapping.SaleAccount, line.Quantity, line.UnitPrice * line.Quantity);
        }).ToList();
        if (order.ShippingFee > 0)
        {
            if (string.IsNullOrWhiteSpace(amisSettings.ShippingItemCode))
                return (null, ("ShippingItemMissing", "Đơn có phí vận chuyển nhưng chưa cấu hình mã dịch vụ vận chuyển (Commerce:Misa:Amis:ShippingItemCode)."));
            lines.Add(new MisaSoldLine(amisSettings.ShippingItemCode, amisSettings.ShippingItemName, amisSettings.ShippingUnitName, "",
                2, amisSettings.ShippingSaleAccount, 1, order.ShippingFee));
        }

        MisaBuyer buyer;
        var dueDays = 0;
        if (order.OrganizationId is { } organizationId)
        {
            var organization = await db.BuyerOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == organizationId && x.TenantKey == item.TenantKey, ct);
            if (organization is null) return (null, ("SourceMissing", "Company not found."));
            buyer = await CompanyBuyerAsync(db, organization, ct);
            dueDays = BuyerPaymentTerms.DueDays(organization.PaymentTerms);
        }
        else
        {
            var profile = await db.Profiles.AsNoTracking().FirstOrDefaultAsync(x => x.TenantKey == item.TenantKey && x.UserId == order.BuyerUserId, ct);
            var invoiceToCompany = profile is not null && !string.IsNullOrWhiteSpace(profile.TaxCode) && !string.IsNullOrWhiteSpace(profile.CompanyName);
            buyer = new MisaBuyer(
                forAmis ? amisSettings.RetailCustomerCode.Trim() : "",
                invoiceToCompany ? profile!.CompanyName.Trim() : string.IsNullOrWhiteSpace(profile?.DisplayName) ? "Khách lẻ" : profile!.DisplayName.Trim(),
                invoiceToCompany ? profile!.TaxCode.Trim() : "",
                invoiceToCompany && !string.IsNullOrWhiteSpace(profile!.CompanyAddress) ? profile.CompanyAddress.Trim() : order.DeliveryAddress,
                profile?.Email ?? "", profile?.Phone ?? "");
        }

        var memo = string.IsNullOrWhiteSpace(order.PoNumber) ? $"Bán hàng đơn {item.DocumentNo}" : $"Bán hàng theo PO {order.PoNumber} ({item.DocumentNo})";
        var vatPercent = Math.Round(order.VatRate * 100, 2);
        return (new MisaSale(item.Id, item.DocumentNo, DateOnly.FromDateTime(Local(item.DocumentDate)), buyer, memo, dueDays, vatPercent,
            MisaDocuments.Split(lines, vatPercent, order.Currency)), ("", ""));
    }

    private static async Task<MisaBuyer> CompanyBuyerAsync(CommerceDbContext db, CommerceBuyerOrganizationEntity organization, CancellationToken ct)
    {
        var billing = await db.BuyerAddresses.AsNoTracking()
            .Where(x => x.TenantKey == organization.TenantKey && x.OrganizationId == organization.Id && x.Kind == "billing" && x.Active)
            .OrderByDescending(x => x.IsDefault).FirstOrDefaultAsync(ct);
        var address = billing is null ? "" : string.Join(", ", new[] { billing.Line, billing.Ward, billing.Province }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return new MisaBuyer(CustomerCode(organization), organization.LegalName, organization.TaxCode, address, "", billing?.Phone ?? "");
    }

    /// <summary>Nacoms' AMIS keys customers by tax code; an explicit ERP code wins; Commerce's own code is the last resort.</summary>
    public static string CustomerCode(CommerceBuyerOrganizationEntity organization) =>
        !string.IsNullOrWhiteSpace(organization.ErpCustomerCode) ? organization.ErpCustomerCode.Trim()
        : !string.IsNullOrWhiteSpace(organization.TaxCode) ? organization.TaxCode.Trim()
        : organization.Code;

    /// <summary>
    /// True when AMIS knows the customer code. Otherwise the company is queued for creation (once) and the voucher waits.
    /// Retail (personal) codes must exist in AMIS already.
    /// </summary>
    private async Task<bool> CustomerReadyAsync(CommerceDbContext db, CommerceMisaSyncItemEntity item, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) { Fail(item, "CustomerCodeMissing", "No AMIS customer code."); return false; }
        var customers = await amis.DictionaryAsync(1, refresh: false, ct);
        if (customers is null) { Retry(item, "DictionaryUnavailable", "Could not read AMIS customers."); return false; }
        if (customers.Any(c => string.Equals(MisaAmisClient.Str(c, "account_object_code"), code, StringComparison.OrdinalIgnoreCase))) return true;

        Guid? organizationId = null;
        if (item.Kind == MisaSyncKinds.Sale)
            organizationId = await db.Orders.AsNoTracking().Where(x => x.Id == Guid.Parse(item.SourceKey) && x.TenantKey == item.TenantKey).Select(x => x.OrganizationId).SingleOrDefaultAsync(ct);
        else if (item.Kind == MisaSyncKinds.Receipt)
            organizationId = await db.ReceivableEntries.AsNoTracking().Where(x => x.Id == Guid.Parse(item.SourceKey) && x.TenantKey == item.TenantKey).Select(x => (Guid?)x.OrganizationId).SingleOrDefaultAsync(ct);
        if (organizationId is null) { Fail(item, "CustomerNotInAmis", $"Mã khách {code} chưa có trong AMIS."); return false; }

        var source = organizationId.Value.ToString("D");
        var customer = await db.MisaSyncItems.SingleOrDefaultAsync(
            x => x.TenantKey == item.TenantKey && x.Target == MisaTargets.Amis && x.Kind == MisaSyncKinds.Customer && x.SourceKey == source, ct);
        var now = clock.GetUtcNow();
        if (customer is null)
        {
            db.MisaSyncItems.Add(new CommerceMisaSyncItemEntity
            {
                Id = Guid.NewGuid(), TenantKey = item.TenantKey, Target = MisaTargets.Amis, Kind = MisaSyncKinds.Customer, SourceKey = source,
                Status = MisaSyncStatuses.Pending, NextAttemptAt = now, DocumentDate = now, DocumentNo = code, CreatedAt = now, UpdatedAt = now,
            });
        }
        else if (customer.Status == MisaSyncStatuses.Done)
        {
            // Created through the API; AMIS's dictionary read may lag behind the callback.
            return true;
        }
        else if (customer.Status == MisaSyncStatuses.Failed)
        {
            Fail(item, "CustomerFailed", $"Không tạo được khách {code} trong AMIS: {customer.LastError}");
            return false;
        }
        item.NextAttemptAt = now.AddMinutes(2);
        item.LastError = $"Chờ tạo khách {code} trong AMIS.";
        return false;
    }

    private async Task<Guid?> BranchAsync(CancellationToken ct)
    {
        if (Settings.Amis.BranchId is { } configured && configured != Guid.Empty) return configured;
        var branches = await amis.DictionaryAsync(6, refresh: false, ct);
        var first = branches?.FirstOrDefault(b => MisaAmisClient.Str(b, "organization_unit_type_id") is "1" or "") ?? default;
        var id = first.ValueKind == JsonValueKind.Object
            ? new[] { "branch_id", "organization_unit_id", "id" }.Select(name => MisaAmisClient.Str(first, name)).FirstOrDefault(v => Guid.TryParse(v, out _))
            : null;
        return Guid.TryParse(id, out var branch) ? branch : null;
    }

    /// <summary>Falls back on AMIS's error list for documents whose callback never arrived.</summary>
    private async Task ReconcileAmisErrorsAsync(CommerceDbContext db, string tenant, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var waiting = await db.MisaSyncItems
            .Where(x => x.TenantKey == tenant && x.Target == MisaTargets.Amis && x.Status == MisaSyncStatuses.Sent && x.SentAt < now.AddMinutes(-30))
            .OrderBy(x => x.SentAt).Take(200).ToListAsync(ct);
        if (waiting.Count == 0) return;
        var from = DateOnly.FromDateTime(Local(waiting.Min(x => x.SentAt!.Value)));
        var result = await amis.CallbackErrorsAsync(from, DateOnly.FromDateTime(Local(now)), 0, 500, ct);
        if (!result.Success) return;
        var errors = ParseCallbackData(result.Data).ToDictionary(x => x.OrgRefId, x => x);
        foreach (var item in waiting)
        {
            if (errors.TryGetValue(item.Id, out var error)) Apply(item, error);
            // No error after six hours: AMIS accepted the proposal.
            else if (item.SentAt < now.AddHours(-6)) { item.Status = MisaSyncStatuses.Done; item.LastError = ""; }
            item.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Applies AMIS callback results to the documents they name (unknown ids are ignored).</summary>
    public async Task<int> ApplyCallbackAsync(IReadOnlyList<MisaCallbackResult> results, CancellationToken ct)
    {
        var tenant = Settings.TenantKey.Trim();
        using var scope = HisHopeTenantScope.Begin(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = results.Select(x => x.OrgRefId).ToArray();
        var items = await db.MisaSyncItems.Where(x => x.TenantKey == tenant && x.Target == MisaTargets.Amis && ids.Contains(x.Id)).ToListAsync(ct);
        foreach (var item in items)
        {
            Apply(item, results.Last(x => x.OrgRefId == item.Id));
            item.UpdatedAt = clock.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
        return items.Count;
    }

    private static void Apply(CommerceMisaSyncItemEntity item, MisaCallbackResult result)
    {
        // "Already generated" means the accountant already turned an earlier push into a voucher: it is in AMIS.
        if (result.Success || result.ErrorCode == "IsCreatedVoucher")
        {
            item.Status = MisaSyncStatuses.Done;
            item.LastError = result.Success ? "" : "AMIS: đã sinh chứng từ.";
        }
        else
        {
            item.Status = MisaSyncStatuses.Failed;
            item.LastError = Trim($"{result.ErrorCode}: {result.ErrorMessage}");
        }
    }

    /// <summary>The <c>data</c> of a callback or error list: an array (or a JSON string holding one) of per-document results.</summary>
    public static IReadOnlyList<MisaCallbackResult> ParseCallbackData(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.String && data.GetString() is { Length: > 0 } text)
        {
            try { data = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { return []; }
        }
        if (data.ValueKind == JsonValueKind.Object)
            foreach (var name in new[] { "PageData", "Data", "data" })
                if (MisaAmisClient.TryGet(data, name, out var inner) && inner.ValueKind is JsonValueKind.Array or JsonValueKind.String)
                    return ParseCallbackData(inner);
        if (data.ValueKind != JsonValueKind.Array) return [];
        var list = new List<MisaCallbackResult>();
        foreach (var row in data.EnumerateArray())
        {
            if (!Guid.TryParse(MisaAmisClient.Str(row, "org_refid"), out var id)) continue;
            var success = MisaAmisClient.Bool(row, "success");
            list.Add(new MisaCallbackResult(id, success, MisaAmisClient.Str(row, "error_code"), MisaAmisClient.Str(row, "error_message")));
        }
        return list;
    }

    private void Sent(CommerceMisaSyncItemEntity item, MisaCallResult pushed)
    {
        item.Attempts++;
        if (pushed.Success)
        {
            item.Status = MisaSyncStatuses.Sent;
            item.SentAt = clock.GetUtcNow();
            item.LastError = "";
            return;
        }
        if (pushed.ErrorCode is "InvalidParam" or "IsCreatedVoucher" or "DBAmisNotConnectDBACT" or "AppIDDisconnect" or "InvalidAppID")
            Fail(item, pushed.ErrorCode, pushed.ErrorMessage);
        else
            Retry(item, pushed.ErrorCode, pushed.ErrorMessage, countAttempt: false);
    }

    private void Retry(CommerceMisaSyncItemEntity item, string code, string message, bool countAttempt = true)
    {
        if (countAttempt) item.Attempts++;
        if (item.Attempts >= MaxAttempts) { Fail(item, code, message); return; }
        item.Status = MisaSyncStatuses.Pending;
        item.LastError = Trim($"{code}: {message}");
        item.NextAttemptAt = clock.GetUtcNow().AddMinutes(Math.Min(360, Math.Pow(2, Math.Max(1, item.Attempts))));
    }

    private static void Fail(CommerceMisaSyncItemEntity item, string code, string message)
    {
        item.Status = MisaSyncStatuses.Failed;
        item.LastError = Trim($"{code}: {message}");
    }

    private static string Trim(string text) => text.Length > 1000 ? text[..1000] : text;

    private static DateTime Local(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(7)).DateTime;

    // ---- Operator views ----

    public async Task<IReadOnlyList<CommerceMisaSyncView>> ListAsync(string tenant, string? target, string? status, int skip, int take, CancellationToken ct)
    {
        tenant = CommerceTenantGuard.Require(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var query = db.MisaSyncItems.AsNoTracking().Where(x => x.TenantKey == tenant);
        if (!string.IsNullOrWhiteSpace(target)) query = query.Where(x => x.Target == target);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
        var rows = await query.OrderByDescending(x => x.CreatedAt).Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 201)).ToListAsync(ct);
        return rows.Select(x => new CommerceMisaSyncView(x.Id, x.Target, x.Kind, x.SourceKey, x.Status, x.Attempts, x.NextAttemptAt, x.DocumentDate,
            x.DocumentNo, x.Amount, x.LastError, x.ExternalRef, x.CreatedAt, x.UpdatedAt, x.SentAt)).ToArray();
    }

    public async Task<IReadOnlyDictionary<string, int>> CountsAsync(string tenant, CancellationToken ct)
    {
        tenant = CommerceTenantGuard.Require(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.MisaSyncItems.AsNoTracking().Where(x => x.TenantKey == tenant)
            .GroupBy(x => x.Target + ":" + x.Status).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    /// <summary>Sends a failed (or stuck) document again now. A sent document waiting for AMIS is left alone.</summary>
    public async Task<bool> RetryAsync(string tenant, Guid id, CancellationToken ct)
    {
        tenant = CommerceTenantGuard.Require(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var item = await db.MisaSyncItems.SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenant, ct);
        if (item is null || item.Status == MisaSyncStatuses.Done) return false;
        item.Status = MisaSyncStatuses.Pending;
        item.Attempts = 0;
        item.NextAttemptAt = clock.GetUtcNow();
        item.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<CommerceMisaMappingView>> MappingsAsync(string tenant, CancellationToken ct)
    {
        tenant = CommerceTenantGuard.Require(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var products = await db.Products.AsNoTracking().Where(x => x.TenantKey == tenant).OrderBy(x => x.Sku).Select(x => new { x.Sku, x.Name, x.IsActive }).ToListAsync(ct);
        var mappings = await db.MisaItemMappings.AsNoTracking().Where(x => x.TenantKey == tenant).ToDictionaryAsync(x => x.Sku, ct);
        return products.Select(p => mappings.TryGetValue(p.Sku, out var m)
            ? new CommerceMisaMappingView(p.Sku, p.Name, p.IsActive, m.ItemCode, m.ItemName, m.UnitName, m.StockCode, m.ItemType, m.SaleAccount)
            : new CommerceMisaMappingView(p.Sku, p.Name, p.IsActive, "", "", "", "", 1, "")).ToArray();
    }

    /// <summary>Sets (or clears, with an empty item code) the AMIS item of a SKU. Failed sales waiting on it are retried.</summary>
    public async Task<bool> SaveMappingAsync(string tenant, string sku, CommerceMisaMappingInput input, string actor, CancellationToken ct)
    {
        tenant = CommerceTenantGuard.Require(tenant);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Products.AsNoTracking().AnyAsync(x => x.TenantKey == tenant && x.Sku == sku, ct)) return false;
        var mapping = await db.MisaItemMappings.SingleOrDefaultAsync(x => x.TenantKey == tenant && x.Sku == sku, ct);
        if (mapping is null)
        {
            mapping = new CommerceMisaItemMappingEntity { TenantKey = tenant, Sku = sku };
            db.MisaItemMappings.Add(mapping);
        }
        mapping.ItemCode = input.ItemCode.Trim();
        mapping.ItemName = input.ItemName.Trim();
        mapping.UnitName = input.UnitName.Trim();
        mapping.StockCode = input.StockCode.Trim();
        mapping.ItemType = input.ItemType;
        mapping.SaleAccount = input.SaleAccount.Trim();
        mapping.UpdatedAt = clock.GetUtcNow();
        mapping.UpdatedBy = actor;
        var now = clock.GetUtcNow();
        await db.MisaSyncItems
            .Where(x => x.TenantKey == tenant && x.Status == MisaSyncStatuses.Failed && x.LastError.StartsWith("ItemNotMapped"))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, MisaSyncStatuses.Pending).SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.NextAttemptAt, now).SetProperty(x => x.UpdatedAt, now), ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>AMIS items a SKU can map to (goods, finished products, services), for the mapping screen.</summary>
    public async Task<IReadOnlyList<MisaAmisItem>?> AmisItemsAsync(bool refresh, CancellationToken ct)
    {
        var rows = await amis.DictionaryAsync(2, refresh, ct);
        return rows?.Where(r => MisaAmisClient.Str(r, "inventory_item_type") is "0" or "1" or "2" && !MisaAmisClient.Bool(r, "inactive"))
            .Select(r => new MisaAmisItem(
                MisaAmisClient.Str(r, "inventory_item_code"),
                MisaAmisClient.Str(r, "inventory_item_name"),
                MisaAmisClient.Str(r, "unit_name"),
                int.TryParse(MisaAmisClient.Str(r, "inventory_item_type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) ? type : 1,
                MisaAmisClient.Str(r, "sale_account"),
                MisaAmisClient.Str(r, "default_stock_code")))
            .Where(x => x.Code.Length > 0)
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
