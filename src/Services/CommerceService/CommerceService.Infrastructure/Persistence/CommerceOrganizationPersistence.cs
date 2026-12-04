using System.Collections.Concurrent;
using His.Hope.CommerceService.Application.Organizations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public sealed class CommerceBuyerOrganizationEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string Code { get; set; } = "";
    public string LegalName { get; set; } = "";
    public string TaxCode { get; set; } = "";
    public string Status { get; set; } = BuyerOrganizationStatuses.Pending;
    public string PriceTier { get; set; } = "standard";
    public string PaymentTerms { get; set; } = BuyerPaymentTerms.Prepaid;
    public decimal? CreditLimit { get; set; }
    public string Currency { get; set; } = "VND";
    public decimal? ApprovalThreshold { get; set; }
    public decimal? SecondApprovalThreshold { get; set; }
    public string ErpCustomerCode { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CommerceBuyerAddressEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid OrganizationId { get; set; }
    public string Kind { get; set; } = BuyerAddressKinds.Shipping;
    public string Label { get; set; } = "";
    public string Recipient { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Line { get; set; } = "";
    public string Ward { get; set; } = "";
    public string Province { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class CommerceBuyerMemberEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid OrganizationId { get; set; }
    public string UserId { get; set; } = "";
    public string Role { get; set; } = BuyerMemberRoles.Purchaser;
    public decimal? SpendingLimit { get; set; }
    public string Status { get; set; } = BuyerMemberStatuses.Active;
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}

internal static class CommerceOrganizationModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CommerceOrderApprovalEntity>(entity =>
        {
            entity.ToTable("commerce_order_approvals");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ApproverUserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Decision).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Comment).HasMaxLength(1000).IsRequired();
            // One decision per approver per order.
            entity.HasIndex(x => new { x.TenantKey, x.OrderId, x.ApproverUserId }).IsUnique();
        });

        modelBuilder.Entity<CommerceBuyerOrganizationEntity>(entity =>
        {
            entity.ToTable("commerce_buyer_organizations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Code).HasMaxLength(30).IsRequired();
            entity.Property(x => x.LegalName).HasMaxLength(300).IsRequired();
            entity.Property(x => x.TaxCode).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.PriceTier).HasMaxLength(30).IsRequired();
            entity.Property(x => x.PaymentTerms).HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreditLimit).HasPrecision(18, 4);
            entity.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            entity.Property(x => x.ApprovalThreshold).HasPrecision(18, 4);
            entity.Property(x => x.SecondApprovalThreshold).HasPrecision(18, 4);
            entity.Property(x => x.ErpCustomerCode).HasMaxLength(50).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantKey, x.TaxCode }).IsUnique().HasFilter("\"TaxCode\" <> ''");
            entity.HasIndex(x => new { x.TenantKey, x.Status });
        });

        modelBuilder.Entity<CommerceBuyerAddressEntity>(entity =>
        {
            entity.ToTable("commerce_buyer_addresses");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Label).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Recipient).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Phone).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Line).HasMaxLength(300).IsRequired();
            entity.Property(x => x.Ward).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Province).HasMaxLength(100).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.OrganizationId, x.Kind });
        });

        modelBuilder.Entity<CommerceBuyerMemberEntity>(entity =>
        {
            entity.ToTable("commerce_buyer_members");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Role).HasMaxLength(20).IsRequired();
            entity.Property(x => x.SpendingLimit).HasPrecision(18, 4);
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            // A person is a member of a company at most once (removed rows stay as history).
            entity.HasIndex(x => new { x.TenantKey, x.OrganizationId, x.UserId }).IsUnique().HasFilter("\"Status\" <> 'removed'");
            entity.HasIndex(x => new { x.TenantKey, x.UserId });
        });
    }

    public static BuyerOrganizationSnapshot ToSnapshot(CommerceBuyerOrganizationEntity x, int memberCount = 0) => new(
        x.Id, x.TenantKey, x.Code, x.LegalName, x.TaxCode, x.Status, x.PriceTier, x.PaymentTerms, x.CreditLimit, x.Currency,
        x.ApprovalThreshold, x.SecondApprovalThreshold, x.ErpCustomerCode, x.CreatedAt, x.UpdatedAt, memberCount);

    public static BuyerAddressSnapshot ToSnapshot(CommerceBuyerAddressEntity x) => new(
        x.Id, x.TenantKey, x.OrganizationId, x.Kind, x.Label, x.Recipient, x.Phone, x.Line, x.Ward, x.Province, x.IsDefault, x.Active);

    public static BuyerMemberSnapshot ToSnapshot(CommerceBuyerMemberEntity x, CommerceProfileEntity? profile = null) => new(
        x.TenantKey, x.OrganizationId, x.UserId, x.Role, x.SpendingLimit, x.Status, x.JoinedAt, profile?.DisplayName ?? "", profile?.Email ?? "");

    public static Dictionary<string, object?> AuditValues(CommerceBuyerOrganizationEntity x) => new()
    {
        ["code"] = x.Code,
        ["legalName"] = x.LegalName,
        ["taxCode"] = x.TaxCode,
        ["status"] = x.Status,
        ["priceTier"] = x.PriceTier,
        ["paymentTerms"] = x.PaymentTerms,
        ["creditLimit"] = x.CreditLimit,
        ["approvalThreshold"] = x.ApprovalThreshold,
        ["secondApprovalThreshold"] = x.SecondApprovalThreshold,
        ["erpCustomerCode"] = x.ErpCustomerCode,
    };
}

public sealed class PostgresCommerceOrganizationPersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceOrganizationPersistence
{
    public async Task<IReadOnlyList<BuyerOrganizationSnapshot>> ListAsync(string tenantKey, string? search, string? status, int skip, int take, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.BuyerOrganizations.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            query = query.Where(x => EF.Functions.ILike(x.LegalName, pattern, @"\") || EF.Functions.ILike(x.Code, pattern, @"\") ||
                                     EF.Functions.ILike(x.TaxCode, pattern, @"\") || EF.Functions.ILike(x.ErpCustomerCode, pattern, @"\"));
        }
        var rows = await query.OrderBy(x => x.LegalName).ThenBy(x => x.Id)
            .Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 501))
            .Select(x => new
            {
                Organization = x,
                Members = db.BuyerMembers.Count(m => m.TenantKey == tenantKey && m.OrganizationId == x.Id && m.Status != BuyerMemberStatuses.Removed),
            })
            .ToListAsync(cancellationToken);
        return rows.Select(row => CommerceOrganizationModel.ToSnapshot(row.Organization, row.Members)).ToArray();
    }

    public async Task<BuyerOrganizationSnapshot?> GetAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.BuyerOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
        if (row is null) return null;
        var members = await db.BuyerMembers.CountAsync(m => m.TenantKey == tenantKey && m.OrganizationId == id && m.Status != BuyerMemberStatuses.Removed, cancellationToken);
        return CommerceOrganizationModel.ToSnapshot(row, members);
    }

    public async Task<BuyerOrganizationSnapshot?> CreateAsync(BuyerOrganizationSnapshot organization, CancellationToken cancellationToken = default)
    {
        var tenantKey = CommerceTenantGuard.Require(organization.TenantKey, nameof(organization));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var entity = new CommerceBuyerOrganizationEntity
            {
                Id = organization.Id == Guid.Empty ? Guid.NewGuid() : organization.Id,
                TenantKey = tenantKey,
                Code = organization.Code.Trim(),
                LegalName = organization.LegalName.Trim(),
                TaxCode = BuyerOrganizationRules.NormalizeTaxCode(organization.TaxCode),
                Status = organization.Status,
                PriceTier = organization.PriceTier,
                PaymentTerms = organization.PaymentTerms,
                CreditLimit = organization.CreditLimit,
                Currency = organization.Currency,
                ApprovalThreshold = organization.ApprovalThreshold,
                SecondApprovalThreshold = organization.SecondApprovalThreshold,
                ErpCustomerCode = organization.ErpCustomerCode.Trim(),
                CreatedAt = CommerceAuditChain.NormalizeTimestamp(DateTimeOffset.UtcNow),
            };
            entity.UpdatedAt = entity.CreatedAt;
            db.BuyerOrganizations.Add(entity);
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", entity.Id.ToString("D"), "buyer_organization.created",
                CommerceAuditWriter.Diff(null, CommerceOrganizationModel.AuditValues(entity)), cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return CommerceOrganizationModel.ToSnapshot(entity);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }
        });
    }

    public async Task<(BuyerOrganizationSnapshot? Organization, string? Error)> UpdateAsync(
        Guid id, string tenantKey, BuyerOrganizationInput input, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<(BuyerOrganizationSnapshot?, string?)>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Row lock: two operators saving the same company serialize here, then the second one
            // sees the first one's UpdatedAt and gets concurrency_conflict.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM commerce_buyer_organizations WHERE \"Id\" = {id} AND \"TenantKey\" = {tenantKey} FOR UPDATE", cancellationToken);
            var entity = await db.BuyerOrganizations.SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
            if (entity is null) return (null, "not_found");
            if (CommerceAuditChain.NormalizeTimestamp(entity.UpdatedAt) != CommerceAuditChain.NormalizeTimestamp(expectedUpdatedAt))
                return (null, "concurrency_conflict");
            var before = CommerceOrganizationModel.AuditValues(entity);
            entity.Code = input.Code.Trim();
            entity.LegalName = input.LegalName.Trim();
            entity.TaxCode = BuyerOrganizationRules.NormalizeTaxCode(input.TaxCode);
            entity.PriceTier = input.PriceTier.Trim().ToLowerInvariant();
            entity.PaymentTerms = input.PaymentTerms;
            entity.CreditLimit = input.CreditLimit;
            entity.ApprovalThreshold = input.ApprovalThreshold;
            entity.SecondApprovalThreshold = input.SecondApprovalThreshold;
            entity.ErpCustomerCode = (input.ErpCustomerCode ?? "").Trim();
            entity.UpdatedAt = CommerceAuditChain.NormalizeTimestamp(DateTimeOffset.UtcNow);
            var changes = CommerceAuditWriter.Diff(before, CommerceOrganizationModel.AuditValues(entity));
            if (changes.Count > 0)
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", id.ToString("D"), "buyer_organization.updated", changes, cancellationToken);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return (null, "duplicate_code_or_tax_code");
            }
            var members = await db.BuyerMembers.CountAsync(m => m.TenantKey == tenantKey && m.OrganizationId == id && m.Status != BuyerMemberStatuses.Removed, cancellationToken);
            return (CommerceOrganizationModel.ToSnapshot(entity, members), null);
        });
    }

    public async Task<(BuyerOrganizationSnapshot? Organization, string? Error)> SetStatusAsync(Guid id, string tenantKey, string status, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<(BuyerOrganizationSnapshot?, string?)>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var entity = await db.BuyerOrganizations.SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
            if (entity is null) return (null, "not_found");
            if (!BuyerOrganizationStatuses.CanTransition(entity.Status, status)) return (null, "invalid_status_transition");
            if (status == BuyerOrganizationStatuses.Active &&
                !await db.BuyerAddresses.AnyAsync(a => a.TenantKey == tenantKey && a.OrganizationId == id && a.Kind == BuyerAddressKinds.Billing && a.Active, cancellationToken))
                return (null, "billing_address_required");
            if (entity.Status != status)
            {
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", id.ToString("D"), "buyer_organization.status_changed",
                    [new CommerceAuditChange("status", entity.Status, status)], cancellationToken);
                entity.Status = status;
                entity.UpdatedAt = CommerceAuditChain.NormalizeTimestamp(DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return (CommerceOrganizationModel.ToSnapshot(entity), null);
        });
    }

    public async Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembersAsync(Guid organizationId, string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await (
                from member in db.BuyerMembers.AsNoTracking()
                where member.TenantKey == tenantKey && member.OrganizationId == organizationId && member.Status != BuyerMemberStatuses.Removed
                join profile in db.Profiles.AsNoTracking()
                    on new { member.TenantKey, member.UserId } equals new { profile.TenantKey, profile.UserId } into profiles
                from profile in profiles.DefaultIfEmpty()
                orderby member.JoinedAt
                select new { member, profile })
            .ToListAsync(cancellationToken);
        return rows.Select(row => CommerceOrganizationModel.ToSnapshot(row.member, row.profile)).ToArray();
    }

    public async Task<BuyerMemberSnapshot?> UpsertMemberAsync(Guid organizationId, string tenantKey, string userId, string role, decimal? spendingLimit, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await db.BuyerOrganizations.AnyAsync(x => x.Id == organizationId && x.TenantKey == tenantKey, cancellationToken))
                return null;
            var member = await db.BuyerMembers.SingleOrDefaultAsync(
                x => x.TenantKey == tenantKey && x.OrganizationId == organizationId && x.UserId == userId && x.Status != BuyerMemberStatuses.Removed,
                cancellationToken);
            var before = member is null ? null : new Dictionary<string, object?> { ["role"] = member.Role, ["spendingLimit"] = member.SpendingLimit };
            if (member is null)
            {
                member = new CommerceBuyerMemberEntity
                {
                    Id = Guid.NewGuid(), TenantKey = tenantKey, OrganizationId = organizationId, UserId = userId,
                    Status = BuyerMemberStatuses.Active, JoinedAt = DateTimeOffset.UtcNow,
                };
                db.BuyerMembers.Add(member);
            }
            member.Role = role;
            member.SpendingLimit = spendingLimit;
            var changes = CommerceAuditWriter.Diff(before, new Dictionary<string, object?> { ["userId"] = userId, ["role"] = role, ["spendingLimit"] = spendingLimit });
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", organizationId.ToString("D"),
                before is null ? "buyer_member.added" : "buyer_member.updated", changes, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommerceOrganizationModel.ToSnapshot(member);
        });
    }

    public async Task<string?> RemoveMemberAsync(Guid organizationId, string tenantKey, string userId, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var members = await db.BuyerMembers
                .Where(x => x.TenantKey == tenantKey && x.OrganizationId == organizationId && x.Status != BuyerMemberStatuses.Removed)
                .ToListAsync(cancellationToken);
            var member = members.SingleOrDefault(x => x.UserId == userId);
            if (member is null) return "not_found";
            if (member.Role == BuyerMemberRoles.Admin && members.Count(x => x.Role == BuyerMemberRoles.Admin) == 1 && members.Count > 1)
                return "last_admin";
            member.Status = BuyerMemberStatuses.Removed;
            member.RemovedAt = DateTimeOffset.UtcNow;
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", organizationId.ToString("D"), "buyer_member.removed",
                [new CommerceAuditChange("userId", userId, null)], cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        });
    }

    public async Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembershipsOfUserAsync(string tenantKey, string userId, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.BuyerMembers.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.UserId == userId && x.Status == BuyerMemberStatuses.Active)
            .OrderBy(x => x.JoinedAt)
            .ToListAsync(cancellationToken);
        return rows.Select(row => CommerceOrganizationModel.ToSnapshot(row)).ToArray();
    }

    public async Task<IReadOnlyList<BuyerAddressSnapshot>> ListAddressesAsync(Guid organizationId, string tenantKey, bool includeInactive, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.BuyerAddresses.AsNoTracking().Where(x => x.TenantKey == tenantKey && x.OrganizationId == organizationId);
        if (!includeInactive) query = query.Where(x => x.Active);
        var rows = await query.OrderBy(x => x.Kind).ThenByDescending(x => x.IsDefault).ThenBy(x => x.Label).ToListAsync(cancellationToken);
        return rows.Select(CommerceOrganizationModel.ToSnapshot).ToArray();
    }

    public async Task<BuyerAddressSnapshot?> UpsertAddressAsync(BuyerAddressSnapshot address, CancellationToken cancellationToken = default)
    {
        var tenantKey = CommerceTenantGuard.Require(address.TenantKey, nameof(address));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await db.BuyerOrganizations.AnyAsync(x => x.Id == address.OrganizationId && x.TenantKey == tenantKey, cancellationToken))
                return null;
            CommerceBuyerAddressEntity? entity = null;
            if (address.Id != Guid.Empty)
            {
                entity = await db.BuyerAddresses.SingleOrDefaultAsync(
                    x => x.Id == address.Id && x.TenantKey == tenantKey && x.OrganizationId == address.OrganizationId, cancellationToken);
                if (entity is null) return null;
            }
            var created = entity is null;
            entity ??= new CommerceBuyerAddressEntity { Id = Guid.NewGuid(), TenantKey = tenantKey, OrganizationId = address.OrganizationId };
            if (created) db.BuyerAddresses.Add(entity);
            entity.Kind = address.Kind;
            entity.Label = address.Label.Trim();
            entity.Recipient = address.Recipient.Trim();
            entity.Phone = address.Phone.Trim();
            entity.Line = address.Line.Trim();
            entity.Ward = address.Ward.Trim();
            entity.Province = address.Province.Trim();
            entity.Active = address.Active;
            entity.IsDefault = address.IsDefault && address.Active;
            if (entity.IsDefault)
            {
                await db.BuyerAddresses
                    .Where(x => x.TenantKey == tenantKey && x.OrganizationId == address.OrganizationId && x.Kind == address.Kind && x.Id != entity.Id && x.IsDefault)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsDefault, false), cancellationToken);
            }
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "buyer_organization", address.OrganizationId.ToString("D"),
                created ? "buyer_address.added" : "buyer_address.updated",
                [new CommerceAuditChange("address", null, $"{entity.Kind}: {entity.Label} — {entity.Line}, {entity.Ward}, {entity.Province}"),
                 new CommerceAuditChange("active", null, entity.Active), new CommerceAuditChange("isDefault", null, entity.IsDefault)],
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommerceOrganizationModel.ToSnapshot(entity);
        });
    }
}

/// <summary>Development/test adapter (no CommerceDb): keeps companies in memory.</summary>
internal sealed class InMemoryCommerceOrganizationPersistence : ICommerceOrganizationPersistence
{
    private readonly ConcurrentDictionary<Guid, BuyerOrganizationSnapshot> _organizations = new();
    private readonly ConcurrentDictionary<(Guid, string), BuyerMemberSnapshot> _members = new();
    private readonly ConcurrentDictionary<Guid, BuyerAddressSnapshot> _addresses = new();

    public Task<IReadOnlyList<BuyerOrganizationSnapshot>> ListAsync(string tenantKey, string? search, string? status, int skip, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BuyerOrganizationSnapshot>>(_organizations.Values
            .Where(x => x.TenantKey == tenantKey && (status is null || x.Status == status) &&
                        (string.IsNullOrWhiteSpace(search) || x.LegalName.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Code.Contains(search, StringComparison.OrdinalIgnoreCase) || x.TaxCode.Contains(search, StringComparison.Ordinal)))
            .OrderBy(x => x.LegalName).Skip(skip).Take(take).Select(WithCount).ToArray());

    public Task<BuyerOrganizationSnapshot?> GetAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(_organizations.TryGetValue(id, out var x) && x.TenantKey == tenantKey ? WithCount(x) : null);

    public Task<BuyerOrganizationSnapshot?> CreateAsync(BuyerOrganizationSnapshot organization, CancellationToken cancellationToken = default)
    {
        var taxCode = BuyerOrganizationRules.NormalizeTaxCode(organization.TaxCode);
        if (_organizations.Values.Any(x => x.TenantKey == organization.TenantKey &&
                                           (x.Code == organization.Code || (taxCode.Length > 0 && x.TaxCode == taxCode))))
            return Task.FromResult<BuyerOrganizationSnapshot?>(null);
        var now = DateTimeOffset.UtcNow;
        var saved = organization with { Id = organization.Id == Guid.Empty ? Guid.NewGuid() : organization.Id, TaxCode = taxCode, CreatedAt = now, UpdatedAt = now };
        _organizations[saved.Id] = saved;
        return Task.FromResult<BuyerOrganizationSnapshot?>(saved);
    }

    public Task<(BuyerOrganizationSnapshot? Organization, string? Error)> UpdateAsync(Guid id, string tenantKey, BuyerOrganizationInput input, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        if (!_organizations.TryGetValue(id, out var x) || x.TenantKey != tenantKey) return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((null, "not_found"));
        if (x.UpdatedAt != expectedUpdatedAt) return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((null, "concurrency_conflict"));
        var saved = x with
        {
            Code = input.Code.Trim(), LegalName = input.LegalName.Trim(), TaxCode = BuyerOrganizationRules.NormalizeTaxCode(input.TaxCode),
            PriceTier = input.PriceTier, PaymentTerms = input.PaymentTerms, CreditLimit = input.CreditLimit,
            ApprovalThreshold = input.ApprovalThreshold, SecondApprovalThreshold = input.SecondApprovalThreshold,
            ErpCustomerCode = input.ErpCustomerCode ?? "", UpdatedAt = DateTimeOffset.UtcNow,
        };
        _organizations[id] = saved;
        return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((WithCount(saved), null));
    }

    public Task<(BuyerOrganizationSnapshot? Organization, string? Error)> SetStatusAsync(Guid id, string tenantKey, string status, CancellationToken cancellationToken = default)
    {
        if (!_organizations.TryGetValue(id, out var x) || x.TenantKey != tenantKey) return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((null, "not_found"));
        if (!BuyerOrganizationStatuses.CanTransition(x.Status, status)) return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((null, "invalid_status_transition"));
        if (status == BuyerOrganizationStatuses.Active && !_addresses.Values.Any(a => a.OrganizationId == id && a.Kind == BuyerAddressKinds.Billing && a.Active))
            return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((null, "billing_address_required"));
        var saved = x with { Status = status, UpdatedAt = DateTimeOffset.UtcNow };
        _organizations[id] = saved;
        return Task.FromResult<(BuyerOrganizationSnapshot?, string?)>((saved, null));
    }

    public Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembersAsync(Guid organizationId, string tenantKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BuyerMemberSnapshot>>(_members.Values.Where(x => x.OrganizationId == organizationId && x.TenantKey == tenantKey && x.Status != BuyerMemberStatuses.Removed).ToArray());

    public Task<BuyerMemberSnapshot?> UpsertMemberAsync(Guid organizationId, string tenantKey, string userId, string role, decimal? spendingLimit, CancellationToken cancellationToken = default)
    {
        if (!_organizations.TryGetValue(organizationId, out var x) || x.TenantKey != tenantKey) return Task.FromResult<BuyerMemberSnapshot?>(null);
        var member = new BuyerMemberSnapshot(tenantKey, organizationId, userId, role, spendingLimit, BuyerMemberStatuses.Active, DateTimeOffset.UtcNow);
        _members[(organizationId, userId)] = member;
        return Task.FromResult<BuyerMemberSnapshot?>(member);
    }

    public Task<string?> RemoveMemberAsync(Guid organizationId, string tenantKey, string userId, CancellationToken cancellationToken = default)
    {
        var active = _members.Values.Where(x => x.OrganizationId == organizationId && x.TenantKey == tenantKey && x.Status != BuyerMemberStatuses.Removed).ToArray();
        var member = active.SingleOrDefault(x => x.UserId == userId);
        if (member is null) return Task.FromResult<string?>("not_found");
        if (member.Role == BuyerMemberRoles.Admin && active.Count(x => x.Role == BuyerMemberRoles.Admin) == 1 && active.Length > 1)
            return Task.FromResult<string?>("last_admin");
        _members[(organizationId, userId)] = member with { Status = BuyerMemberStatuses.Removed };
        return Task.FromResult<string?>(null);
    }

    public Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembershipsOfUserAsync(string tenantKey, string userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BuyerMemberSnapshot>>(_members.Values.Where(x => x.TenantKey == tenantKey && x.UserId == userId && x.Status == BuyerMemberStatuses.Active).ToArray());

    public Task<IReadOnlyList<BuyerAddressSnapshot>> ListAddressesAsync(Guid organizationId, string tenantKey, bool includeInactive, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BuyerAddressSnapshot>>(_addresses.Values.Where(x => x.OrganizationId == organizationId && x.TenantKey == tenantKey && (includeInactive || x.Active)).ToArray());

    public Task<BuyerAddressSnapshot?> UpsertAddressAsync(BuyerAddressSnapshot address, CancellationToken cancellationToken = default)
    {
        if (!_organizations.TryGetValue(address.OrganizationId, out var x) || x.TenantKey != address.TenantKey) return Task.FromResult<BuyerAddressSnapshot?>(null);
        var saved = address with { Id = address.Id == Guid.Empty ? Guid.NewGuid() : address.Id };
        if (saved.IsDefault)
            foreach (var other in _addresses.Values.Where(a => a.OrganizationId == address.OrganizationId && a.Kind == address.Kind && a.Id != saved.Id && a.IsDefault))
                _addresses[other.Id] = other with { IsDefault = false };
        _addresses[saved.Id] = saved;
        return Task.FromResult<BuyerAddressSnapshot?>(saved);
    }

    private BuyerOrganizationSnapshot WithCount(BuyerOrganizationSnapshot x) =>
        x with { MemberCount = _members.Values.Count(m => m.OrganizationId == x.Id && m.Status != BuyerMemberStatuses.Removed) };
}
