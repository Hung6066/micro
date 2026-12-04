using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public static class CommerceComplaintCategories
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "product_defect", "wrong_item", "missing_item", "delivery", "payment", "other",
    };
}

public static class CommerceComplaintStatuses
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Resolved = "resolved";
    public const string Rejected = "rejected";
    public static readonly IReadOnlySet<string> OperatorSettable = new HashSet<string>(StringComparer.Ordinal) { InProgress, Resolved, Rejected };
}

/// <summary>A buyer complaint (khiếu nại), about an order or in general, and how Nacoms answered it.</summary>
public sealed class CommerceComplaintEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string BuyerUserId { get; set; } = "";
    public Guid? OrganizationId { get; set; }
    public Guid? OrderId { get; set; }
    public string Category { get; set; } = "other";
    public string Message { get; set; } = "";
    public string ContactPhone { get; set; } = "";
    public string Status { get; set; } = CommerceComplaintStatuses.Open;
    public string Resolution { get; set; } = "";
    public string HandledBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    internal static void Configure(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<CommerceComplaintEntity>(entity =>
        {
            entity.ToTable("commerce_complaints");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.BuyerUserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Category).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(2000).IsRequired();
            entity.Property(x => x.ContactPhone).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Resolution).HasMaxLength(2000).IsRequired();
            entity.Property(x => x.HandledBy).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantKey, x.BuyerUserId, x.CreatedAt });
        });
}

public sealed record CommerceComplaintView(
    Guid Id,
    string BuyerUserId,
    Guid? OrganizationId,
    Guid? OrderId,
    string Category,
    string Message,
    string ContactPhone,
    string Status,
    string Resolution,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt);

public sealed class CommerceComplaintStore(IDbContextFactory<CommerceDbContext> dbFactory)
{
    public async Task<CommerceComplaintView> CreateAsync(string tenantKey, string buyerUserId, Guid? organizationId, Guid? orderId,
        string category, string message, string contactPhone, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // The audit chain is written inside the change's transaction (and retried with it).
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var entity = new CommerceComplaintEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, BuyerUserId = buyerUserId, OrganizationId = organizationId, OrderId = orderId,
            Category = category, Message = message.Trim(), ContactPhone = contactPhone.Trim(), CreatedAt = now, UpdatedAt = now,
        };
        db.Complaints.Add(entity);
        // The buyer gets a receipt with the complaint code (Bộ Công Thương: the complaint is acknowledged).
        db.Notifications.Add(new CommerceNotificationEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, UserId = buyerUserId, Title = "Đã nhận khiếu nại",
            Message = $"Nacoms đã nhận khiếu nại {entity.Id.ToString()[..8].ToUpperInvariant()} và sẽ phản hồi trong 3 ngày làm việc.",
            CreatedAt = now,
        });
        await CommerceAuditWriter.AppendAsync(db, tenantKey, "complaint", entity.Id.ToString("D"), "complaint.created",
            [new CommerceAuditChange("category", null, category), new CommerceAuditChange("orderId", null, orderId?.ToString("D"))], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToView(entity);
        });
    }

    public async Task<IReadOnlyList<CommerceComplaintView>> ListAsync(string tenantKey, string? buyerUserId, string? status, int skip, int take, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Complaints.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (buyerUserId is not null) query = query.Where(x => x.BuyerUserId == buyerUserId);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
        var rows = await query.OrderByDescending(x => x.CreatedAt).Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 201)).ToListAsync(cancellationToken);
        return rows.Select(ToView).ToArray();
    }

    /// <summary>Operator answer: status and resolution text; the buyer is notified.</summary>
    public async Task<CommerceComplaintView?> AnswerAsync(string tenantKey, Guid id, string status, string resolution, string actor, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var entity = await db.Complaints.SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
        if (entity is null) return null;
        var before = entity.Status;
        var now = DateTimeOffset.UtcNow;
        entity.Status = status;
        entity.Resolution = resolution.Trim();
        entity.HandledBy = actor;
        entity.UpdatedAt = now;
        entity.ResolvedAt = status is CommerceComplaintStatuses.Resolved or CommerceComplaintStatuses.Rejected ? now : null;
        db.Notifications.Add(new CommerceNotificationEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, UserId = entity.BuyerUserId, Title = "Khiếu nại được cập nhật",
            Message = $"Khiếu nại {entity.Id.ToString()[..8].ToUpperInvariant()}: {StatusLabel(status)}. {entity.Resolution}".Trim(),
            CreatedAt = now,
        });
        await CommerceAuditWriter.AppendAsync(db, tenantKey, "complaint", entity.Id.ToString("D"), "complaint.answered",
            [new CommerceAuditChange("status", before, status), new CommerceAuditChange("resolution", null, entity.Resolution)], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (CommerceComplaintView?)ToView(entity);
        });
    }

    private static string StatusLabel(string status) => status switch
    {
        CommerceComplaintStatuses.InProgress => "đang xử lý",
        CommerceComplaintStatuses.Resolved => "đã giải quyết",
        CommerceComplaintStatuses.Rejected => "không chấp nhận",
        _ => "đã tiếp nhận",
    };

    private static CommerceComplaintView ToView(CommerceComplaintEntity x) =>
        new(x.Id, x.BuyerUserId, x.OrganizationId, x.OrderId, x.Category, x.Message, x.ContactPhone, x.Status, x.Resolution, x.CreatedAt, x.UpdatedAt, x.ResolvedAt);
}
