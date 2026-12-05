using System.Text.Json;
using His.Hope.CommerceService.Application;
using His.Hope.CommerceService.Application.Customer;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Saga;
using His.Hope.Infrastructure.Configuration;
using His.Hope.Infrastructure.Outbox;
using His.Hope.Persistence;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public sealed class CommerceDbContext(DbContextOptions<CommerceDbContext> options) : DbContext(options)
{
    public DbSet<CommerceOrderEntity> Orders => Set<CommerceOrderEntity>();
    public DbSet<CommerceProductEntity> Products => Set<CommerceProductEntity>();
    public DbSet<CommerceOrderLineEntity> OrderLines => Set<CommerceOrderLineEntity>();
    public DbSet<CommerceCartEntity> Carts => Set<CommerceCartEntity>();
    public DbSet<CommerceCartLineEntity> CartLines => Set<CommerceCartLineEntity>();
    public DbSet<CommerceProfileEntity> Profiles => Set<CommerceProfileEntity>();
    public DbSet<CommerceNotificationEntity> Notifications => Set<CommerceNotificationEntity>();
    public DbSet<CommerceRfqEntity> Rfqs => Set<CommerceRfqEntity>();
    public DbSet<CommerceRfqLineEntity> RfqLines => Set<CommerceRfqLineEntity>();
    public DbSet<CommerceOutboxMessageEntity> OutboxMessages => Set<CommerceOutboxMessageEntity>();
    public DbSet<CommerceShipmentEntity> Shipments => Set<CommerceShipmentEntity>();
    public DbSet<CommerceManufacturingProductEntity> ManufacturingProducts => Set<CommerceManufacturingProductEntity>();
    public DbSet<CommerceAuditEventEntity> AuditEvents => Set<CommerceAuditEventEntity>();
    public DbSet<CommerceBuyerOrganizationEntity> BuyerOrganizations => Set<CommerceBuyerOrganizationEntity>();
    public DbSet<CommerceBuyerAddressEntity> BuyerAddresses => Set<CommerceBuyerAddressEntity>();
    public DbSet<CommerceBuyerMemberEntity> BuyerMembers => Set<CommerceBuyerMemberEntity>();
    public DbSet<CommerceOrderApprovalEntity> OrderApprovals => Set<CommerceOrderApprovalEntity>();
    public DbSet<CommerceReceivableEntryEntity> ReceivableEntries => Set<CommerceReceivableEntryEntity>();
    public DbSet<CommerceComplaintEntity> Complaints => Set<CommerceComplaintEntity>();
    public DbSet<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSyncItemEntity> MisaSyncItems => Set<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSyncItemEntity>();
    public DbSet<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaItemMappingEntity> MisaItemMappings => Set<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaItemMappingEntity>();

    /// <summary>Plan 2.8: every Commerce context soft-deletes business records and refuses to delete legal ones.</summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.AddInterceptors(CommerceSoftDeleteInterceptor.Instance);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        CommerceOrganizationModel.Configure(modelBuilder);
        CommerceReceivablesModel.Configure(modelBuilder);
        CommerceComplaintEntity.Configure(modelBuilder);
        His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaModel.Configure(modelBuilder);
        modelBuilder.Entity<CommerceManufacturingProductEntity>(entity =>
        {
            entity.ToTable("commerce_manufacturing_products");
            entity.HasKey(x => new { x.TenantKey, x.Sku });
            entity.Property(x => x.TenantKey).HasMaxLength(100);
            entity.Property(x => x.Sku).HasMaxLength(100);
            entity.Property(x => x.Name).HasMaxLength(500).IsRequired();
            entity.Property(x => x.BaseUomCode).HasMaxLength(30).IsRequired();
        });

        modelBuilder.Entity<CommerceOrderEntity>(entity =>
        {
            entity.ToTable("commerce_orders");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.BuyerUserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
            entity.Property(x => x.FulfillmentStatus).HasMaxLength(30).IsRequired().HasDefaultValue("");
            entity.Property(x => x.FulfillmentReason).HasMaxLength(100);
            entity.Property(x => x.TotalAmount).HasPrecision(18, 4);
            entity.Property(x => x.Currency).HasMaxLength(3).IsRequired().HasDefaultValue("VND");
            entity.Property(x => x.VatRate).HasPrecision(5, 4).HasDefaultValue(0m);
            entity.Property(x => x.VatAmount).HasPrecision(18, 4).HasDefaultValue(0m);
            entity.Property(x => x.PoNumber).HasMaxLength(100).IsRequired().HasDefaultValue("");
            entity.Property(x => x.ApprovalStatus).HasMaxLength(20).IsRequired().HasDefaultValue("not_required");
            entity.Property(x => x.DeliveryAddress).HasMaxLength(500).IsRequired().HasDefaultValue("");
            entity.Property(x => x.DeliveryNote).HasMaxLength(1000).IsRequired().HasDefaultValue("");
            entity.Property(x => x.ShippingFee).HasPrecision(18, 4).HasDefaultValue(0m);
            entity.Property(x => x.ShippingProvince).HasMaxLength(60).IsRequired().HasDefaultValue("");
            entity.Property(x => x.PaymentMethod).HasMaxLength(30).IsRequired().HasDefaultValue("");
            entity.Property(x => x.TermsVersion).HasMaxLength(30).IsRequired().HasDefaultValue("");
            entity.HasIndex(x => new { x.TenantKey, x.CreatedAt });
            // The buyer's own order list filters on BuyerUserId.
            entity.HasIndex(x => new { x.TenantKey, x.BuyerUserId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantKey, x.OrganizationId, x.CreatedAt });
            entity.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CommerceProductEntity>(entity =>
        {
            entity.ToTable("commerce_products");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Version).IsRowVersion(); // Postgres xmin: optimistic concurrency, no column
            entity.Property(x => x.FoodLabelJson).HasColumnType("text").IsRequired().HasDefaultValue("");
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Sku).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(500).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(4000).IsRequired();
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4);
            entity.Property(x => x.WholesaleUnitPrice).HasPrecision(18, 4);
            entity.Property(x => x.Category).HasMaxLength(100).IsRequired().HasDefaultValue("");
            entity.Property(x => x.PackSize).HasMaxLength(100).IsRequired().HasDefaultValue("");
            entity.Property(x => x.ImageUrl).HasMaxLength(1000).IsRequired().HasDefaultValue("");
            entity.Property(x => x.GalleryImageUrls).HasColumnType("text[]").IsRequired();
            entity.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);
            entity.Property(x => x.SalesUomCode).HasMaxLength(30).IsRequired().HasDefaultValue("");
            entity.HasIndex(x => new { x.TenantKey, x.Sku }).IsUnique();
        });

        modelBuilder.Entity<CommerceOrderLineEntity>(entity =>
        {
            entity.ToTable("commerce_order_lines");
            entity.HasKey(x => x.Id);
            // ADR 019 section 2: denormalized from the order so RLS needs no parent subquery.
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Sku).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(500).IsRequired();
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4);
            entity.HasIndex(x => new { x.OrderId, x.Sku });
            entity.HasIndex(x => new { x.TenantKey, x.OrderId });
        });

        modelBuilder.Entity<CommerceCartEntity>(entity =>
        {
            entity.ToTable("commerce_carts");
            entity.HasKey(x => new { x.TenantKey, x.UserId });
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            entity.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.TenantKey, x.UserId }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CommerceCartLineEntity>(entity =>
        {
            entity.ToTable("commerce_cart_lines");
            entity.HasKey(x => new { x.TenantKey, x.UserId, x.ProductId });
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.UserId });
        });

        modelBuilder.Entity<CommerceProfileEntity>(entity =>
        {
            entity.ToTable("commerce_profiles");
            entity.HasKey(x => new { x.TenantKey, x.UserId });
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(320).IsRequired();
            entity.Property(x => x.Phone).HasMaxLength(50).IsRequired();
            entity.Property(x => x.CompanyName).HasMaxLength(300).IsRequired();
            entity.Property(x => x.PriceTier).HasMaxLength(30).IsRequired();
            entity.Property(x => x.TaxCode).HasMaxLength(20).IsRequired().HasDefaultValue("");
            entity.Property(x => x.CompanyAddress).HasMaxLength(500).IsRequired().HasDefaultValue("");
            entity.Property(x => x.UpdatedAt).IsRequired();
        });

        modelBuilder.Entity<CommerceNotificationEntity>(entity =>
        {
            entity.ToTable("commerce_notifications");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.UserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(2000).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.UserId, x.CreatedAt });
        });

        modelBuilder.Entity<CommerceAuditEventEntity>(entity =>
        {
            entity.ToTable("commerce_audit_events");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.EntityType).HasMaxLength(50).IsRequired();
            entity.Property(x => x.EntityId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Actor).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Changes).IsRequired();
            entity.Property(x => x.CorrelationId).HasMaxLength(200);
            entity.Property(x => x.PreviousHash).HasMaxLength(64);
            entity.Property(x => x.Hash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.TenantKey, x.ChainSequence }).IsUnique();
            entity.HasIndex(x => new { x.TenantKey, x.EntityType, x.EntityId });
            entity.HasIndex(x => new { x.TenantKey, x.OccurredAt });
        });

        modelBuilder.Entity<CommerceRfqEntity>(entity =>
        {
            entity.ToTable("commerce_rfqs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Version).IsRowVersion();
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.BuyerUserId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(4000).IsRequired();
            entity.Property(x => x.QuotedTotal).HasPrecision(18, 4);
            entity.Property(x => x.OperatorNotes).HasMaxLength(4000);
            entity.Property(x => x.RespondedBy).HasMaxLength(200);
            entity.Property(x => x.BuyerDecidedBy).HasMaxLength(200);
            entity.HasIndex(x => new { x.TenantKey, x.OrganizationId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantKey, x.BuyerUserId, x.CreatedAt });
            entity.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.RfqId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CommerceRfqLineEntity>(entity =>
        {
            entity.ToTable("commerce_rfq_lines");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Notes).HasMaxLength(1000);
            entity.Property(x => x.QuotedUnitPrice).HasPrecision(18, 4);
            entity.HasIndex(x => new { x.RfqId, x.ProductId });
            entity.HasIndex(x => new { x.TenantKey, x.RfqId });
        });

        modelBuilder.Entity<CommerceOutboxMessageEntity>(entity =>
        {
            entity.ToTable("commerce_outbox_messages");
            entity.IsTenantGlobal(
                "Transactional outbox drained by one dispatcher per database connection across tenants; " +
                "rows hold integration events whose tenant travels in the payload and the hishop-tenant-key envelope header.");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Type).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Content).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Error).HasMaxLength(2000);
            entity.HasIndex(x => new { x.Status, x.OccurredAt });
        });
        modelBuilder.Entity<CommerceShipmentEntity>(entity =>
        {
            entity.ToTable("commerce_shipments");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.State).HasMaxLength(32).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProviderShipmentId).HasMaxLength(200);
            entity.HasIndex(x => new { x.TenantKey, x.OrderId }).IsUnique();
            entity.HasIndex(x => new { x.TenantKey, x.IdempotencyKey }).IsUnique();
        });
        CommerceRecordRetention.Configure(modelBuilder);
    }
}

public sealed class CommerceOrderEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string BuyerUserId { get; set; } = "";
    public string Status { get; set; } = "";
    public decimal TotalAmount { get; set; }
    /// <summary>ISO 4217 code of every amount on the order.</summary>
    public string Currency { get; set; } = "VND";
    /// <summary>VAT rate in force when the order was placed (0 on orders from before VAT was recorded).</summary>
    public decimal VatRate { get; set; }
    /// <summary>VAT part of <see cref="TotalAmount"/>.</summary>
    public decimal VatAmount { get; set; }
    /// <summary>Buyer company the order was placed for; null for a personal (retail) order.</summary>
    public Guid? OrganizationId { get; set; }
    /// <summary>Approvers the buyer company needs before the order is placed (0 = none).</summary>
    public int RequiredApprovals { get; set; }
    /// <summary>not_required, pending, approved or rejected.</summary>
    public string ApprovalStatus { get; set; } = "not_required";
    /// <summary>The buyer's own purchase order number.</summary>
    public string PoNumber { get; set; } = "";
    public string DeliveryAddress { get; set; } = "";
    public string DeliveryNote { get; set; } = "";
    /// <summary>Included in TotalAmount.</summary>
    public decimal ShippingFee { get; set; }
    public string ShippingProvince { get; set; } = "";
    public string PaymentMethod { get; set; } = "";
    public string TermsVersion { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string FulfillmentStatus { get; set; } = "";
    public string? FulfillmentReason { get; set; }
    public DateTimeOffset? FulfillmentUpdatedAt { get; set; }
    public List<CommerceOrderLineEntity> Lines { get; set; } = [];
}

public sealed class CommerceProductEntity
{
    /// <summary>Postgres xmin, mapped as the concurrency token.</summary>
    public uint Version { get; set; }

    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public decimal WholesaleUnitPrice { get; set; }
    public int MinOrderQty { get; set; }
    public bool SupportsPrivateLabel { get; set; }
    public bool SupportsExport { get; set; }
    public string Category { get; set; } = "";
    public string PackSize { get; set; } = "";
    public string ImageUrl { get; set; } = "";
    public string[] GalleryImageUrls { get; set; } = [];
    public bool IsActive { get; set; } = true;
    public string SalesUomCode { get; set; } = "";
    /// <summary>JSON of <see cref="CommerceFoodLabel"/>; empty when not entered yet.</summary>
    public string FoodLabelJson { get; set; } = "";
}

public sealed class CommerceManufacturingProductEntity
{
    public string TenantKey { get; set; } = "";
    public string Sku { get; set; } = "";
    public Guid ManufacturingProductId { get; set; }
    public string Name { get; set; } = "";
    public string BaseUomCode { get; set; } = "";
    public bool Active { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CommerceOrderLineEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string Uom { get; set; } = "";
}

public sealed class CommerceCartEntity
{
    public string TenantKey { get; set; } = "";
    public string UserId { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public List<CommerceCartLineEntity> Lines { get; set; } = [];
}

public sealed class CommerceCartLineEntity
{
    public string TenantKey { get; set; } = "";
    public string UserId { get; set; } = "";
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
}

public sealed class CommerceProfileEntity
{
    public string TenantKey { get; set; } = "";
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string PriceTier { get; set; } = "standard";
    /// <summary>Vietnamese tax code (MST) of the buyer's company, for VAT invoices.</summary>
    public string TaxCode { get; set; } = "";
    /// <summary>Registered company address, printed on invoices and offered as the delivery address.</summary>
    public string CompanyAddress { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CommerceNotificationEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public bool IsRead { get; set; }
}

public sealed class CommerceRfqEntity
{
    /// <summary>Postgres xmin, mapped as the concurrency token.</summary>
    public uint Version { get; set; }

    /// <summary>The order the accepted quote became (at most one).</summary>
    public Guid? OrderId { get; set; }

    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string BuyerUserId { get; set; } = "";
    public string Status { get; set; } = "submitted";
    public string Message { get; set; } = "";
    public decimal? QuotedTotal { get; set; }
    public string? OperatorNotes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    /// <summary>Operator who sent the latest quote / decision.</summary>
    public string? RespondedBy { get; set; }
    /// <summary>Buyer company the RFQ was sent for; null for a personal (retail) request.</summary>
    public Guid? OrganizationId { get; set; }
    /// <summary>Until when the buyer can accept the quote.</summary>
    public DateTimeOffset? ValidUntil { get; set; }
    public DateTimeOffset? BuyerDecidedAt { get; set; }
    public string? BuyerDecidedBy { get; set; }
    public List<CommerceRfqLineEntity> Lines { get; set; } = [];
}

public sealed class CommerceRfqLineEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid RfqId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public string? Notes { get; set; }
    /// <summary>Operator's unit price for this line; null when the quote is a total only.</summary>
    public decimal? QuotedUnitPrice { get; set; }
}

public sealed class CommerceOutboxMessageEntity
{
    public Guid Id { get; set; }
    public string Type { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? ProcessedOn { get; set; }
    public string Status { get; set; } = OutboxStatus.Pending;
    public int RetryCount { get; set; }
    public string? Error { get; set; }
}

public sealed class PostgresCommerceOrderPersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceOrderPersistence
{
    public Task SaveOrderAndOutboxAsync(
        CommerceOrderSnapshot order,
        CommerceOrderPlacedV1 @event,
        CancellationToken cancellationToken = default) =>
        SaveOrderAndOutboxAsync(order, @event, null, cancellationToken);

    public async Task SaveOrderAndOutboxAsync(
        CommerceOrderSnapshot order,
        CommerceOrderPlacedV1 @event,
        CommerceOrderPlacementEffects? effects,
        CancellationToken cancellationToken = default)
    {
        var tenantKey = CommerceTenantGuard.Require(order.TenantKey, nameof(order));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // A user transaction must run inside the execution strategy (UseHisHopeNpgsql enables
        // retry-on-failure, which otherwise rejects BeginTransaction); a retry starts clean.
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // Company on deferred terms over its credit limit (or overdue): the order waits for a credit review.
            var creditReview = order.OrganizationId is { } creditOrganizationId && order.RequiredApprovals == 0 &&
                               order.Status == "pending" &&
                               await CommerceCreditGate.NeedsReviewAsync(db, tenantKey, creditOrganizationId, order.TotalAmount, order.Id, DateTimeOffset.UtcNow, cancellationToken);
            if (creditReview)
                order = order with { Status = "credit_review" };

            if (!await db.Orders.AnyAsync(x => x.Id == order.Id && x.TenantKey == tenantKey, cancellationToken))
            {
                if (effects is not null)
                    await ApplyPlacementEffectsAsync(db, tenantKey, order.Id, effects, cancellationToken);
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", order.Id.ToString("D"), "order.placed",
                    CommerceAuditWriter.Diff(null, new Dictionary<string, object?>
                    {
                        ["buyerUserId"] = order.BuyerUserId,
                        ["status"] = order.Status,
                        ["totalAmount"] = order.TotalAmount,
                        ["currency"] = order.Currency,
                        ["vatRate"] = order.VatRate,
                        ["vatAmount"] = order.VatAmount,
                        ["lines"] = order.Lines.Count,
                        ["poNumber"] = order.Purchase?.PoNumber,
                    }),
                    cancellationToken);
                db.Orders.Add(new CommerceOrderEntity
                {
                    Id = order.Id,
                    TenantKey = tenantKey,
                    BuyerUserId = order.BuyerUserId,
                    Status = order.Status,
                    TotalAmount = order.TotalAmount,
                    Currency = order.Currency,
                    VatRate = order.VatRate,
                    VatAmount = order.VatAmount,
                    OrganizationId = order.OrganizationId,
                    RequiredApprovals = order.RequiredApprovals,
                    ApprovalStatus = order.RequiredApprovals > 0 ? "pending" : "not_required",
                    PoNumber = order.Purchase?.PoNumber ?? "",
                    DeliveryAddress = order.Purchase?.DeliveryAddress ?? "",
                    DeliveryNote = order.Purchase?.Note ?? "",
                    ShippingFee = order.Delivery?.ShippingFee ?? 0m,
                    ShippingProvince = order.Delivery?.Province ?? "",
                    PaymentMethod = order.Delivery?.PaymentMethod ?? "",
                    TermsVersion = order.Delivery?.TermsVersion ?? "",
                    CreatedAt = order.CreatedAt,
                    FulfillmentStatus = CommerceFulfillmentStatuses.AwaitingAllocation,
                    Lines = order.Lines.Select(line => new CommerceOrderLineEntity
                    {
                        Id = Guid.NewGuid(),
                        TenantKey = tenantKey,
                        OrderId = order.Id,
                        ProductId = line.ProductId,
                        Sku = line.Sku,
                        Name = line.Name,
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        Uom = line.Uom ?? "",
                    }).ToList(),
                });
            }

            // An order waiting for the buyer company's approvers is not placed yet: no OrderPlaced,
            // no payment request, no stock reservation until the last approval (CommerceOrderApprovals).
            if (order.RequiredApprovals == 0 && !creditReview)
                await AddPlacementOutboxAsync(db, @event, order.Currency, cancellationToken);

            // Tell the company's approvers there is an order waiting for them.
            if (order.RequiredApprovals > 0 && order.OrganizationId is { } approvingOrganizationId)
            {
                var approvers = await db.BuyerMembers.AsNoTracking()
                    .Where(x => x.TenantKey == tenantKey && x.OrganizationId == approvingOrganizationId && x.Status == "active" &&
                                (x.Role == "admin" || x.Role == "approver") && x.UserId != order.BuyerUserId)
                    .Select(x => x.UserId).ToListAsync(cancellationToken);
                foreach (var approver in approvers)
                {
                    // One notice per (order, approver): a retried save finds it by primary key instead of scanning messages.
                    var noticeId = CommerceIdempotency.DeriveId("approval-notice", tenantKey, approver, order.Id.ToString("D"));
                    if (await db.Notifications.AnyAsync(x => x.Id == noticeId, cancellationToken)) continue;
                    db.Notifications.Add(new CommerceNotificationEntity
                    {
                        Id = noticeId, TenantKey = tenantKey, UserId = approver, Title = "Đơn chờ bạn duyệt",
                        Message = $"Đơn {order.Id:D} ({order.TotalAmount:N0} {order.Currency}) cần bạn duyệt trong 7 ngày.",
                        CreatedAt = DateTimeOffset.UtcNow,
                    });
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    internal static Guid PaymentRequestEventId(string tenantKey, Guid orderId) =>
        CommerceIdempotency.DeriveId("payment-request", tenantKey, "order", orderId.ToString("D"));

    /// <summary>Empties the cart the order was placed from and stores the buyer's notice (inside the order transaction).</summary>
    private static async Task ApplyPlacementEffectsAsync(CommerceDbContext db, string tenantKey, Guid orderId, CommerceOrderPlacementEffects effects, CancellationToken cancellationToken)
    {
        var cart = effects.CartOwnerKey is null ? null : await db.Carts.Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.TenantKey == tenantKey && x.UserId == effects.CartOwnerKey, cancellationToken);
        if (cart is not null)
        {
            db.CartLines.RemoveRange(cart.Lines);
            cart.UpdatedAt = DateTimeOffset.UtcNow;
        }
        if (effects.RfqId is { } rfqId)
        {
            // One order per accepted quote: the row lock makes a second, concurrent conversion wait and then fail here.
            var rfq = await db.Rfqs.FromSqlInterpolated($"SELECT *, xmin FROM commerce_rfqs WHERE \"Id\" = {rfqId} AND \"TenantKey\" = {tenantKey} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken) ?? throw new InvalidOperationException("quote_not_found");
            if (rfq.Status != "accepted" || rfq.OrderId is not null)
                throw new InvalidOperationException("quote_not_orderable");
            rfq.OrderId = orderId;
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "rfq", rfqId.ToString("D"), "rfq.ordered",
                [new CommerceAuditChange("orderId", null, orderId.ToString("D"))], cancellationToken);
        }
        if (effects.Notification is { } notice &&
            !await db.Notifications.AnyAsync(x => x.Id == notice.Id, cancellationToken))
        {
            db.Notifications.Add(new CommerceNotificationEntity
            {
                Id = notice.Id, TenantKey = tenantKey, UserId = notice.UserId, Title = notice.Title,
                Message = notice.Message, CreatedAt = notice.CreatedAt, IsRead = false,
            });
        }
    }

    /// <summary>Writes Commerce.OrderPlaced.v1 and the payment request for an accepted order (idempotent).</summary>
    internal static async Task AddPlacementOutboxAsync(CommerceDbContext db, CommerceOrderPlacedV1 @event, string currency, CancellationToken cancellationToken)
    {
            if (!await db.OutboxMessages.AnyAsync(x => x.Id == @event.EventId, cancellationToken))
            {
                db.OutboxMessages.Add(new CommerceOutboxMessageEntity
                {
                    Id = @event.EventId,
                    Type = CommerceMessagingContract.OrderPlacedRoutingKey,
                    Content = JsonSerializer.Serialize(@event),
                    OccurredAt = @event.OccurredAt,
                    Status = OutboxStatus.Pending,
                });
            }

            // Payment authorization is a separate bounded context. Publish the
            // request atomically with order acceptance; Billing owns the payment
            // state and must deduplicate by the order idempotency key.
            // Event id derived from the order: the duplicate check is a primary-key lookup, not a scan of every message body.
            var paymentRequest = new PaymentAuthorizationRequestedV1(
                PaymentRequestEventId(@event.TenantKey, @event.OrderId),
                SagaMessagingContract.CurrentSchemaVersion,
                @event.OccurredAt,
                @event.OrderId,
                @event.TenantKey,
                @event.TotalAmount,
                currency,
                $"commerce-order:{@event.OrderId:D}",
                @event.CorrelationId,
                @event.CausationId);
            if (!await db.OutboxMessages.AnyAsync(x => x.Id == paymentRequest.EventId, cancellationToken))
            {
                db.OutboxMessages.Add(new CommerceOutboxMessageEntity
                {
                    Id = paymentRequest.EventId,
                    Type = SagaMessagingContract.PaymentAuthorizationRequested,
                    Content = JsonSerializer.Serialize(paymentRequest),
                    OccurredAt = paymentRequest.OccurredAt,
                    Status = OutboxStatus.Pending,
                });
            }
    }

    public async Task<IReadOnlyList<CommerceOrderView>> GetOrdersAsync(
        string tenantKey,
        string? buyerUserId = null,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Orders.AsNoTracking()
            .Include(order => order.Lines)
            .Where(order => order.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(buyerUserId))
            query = query.Where(order => order.BuyerUserId == buyerUserId);

        var orders = await query
            .OrderByDescending(order => order.CreatedAt)
            .ToListAsync(cancellationToken);
        return orders.Select(ToView).ToArray();
    }

    public async Task<IReadOnlyList<CommerceOrderView>> GetOrdersPageAsync(
        string tenantKey,
        string? buyerUserId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Orders.AsNoTracking().Where(order => order.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(buyerUserId))
            query = query.Where(order => order.BuyerUserId == buyerUserId);
        var orders = await query
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Id)
            .Skip(Math.Max(skip, 0))
            .Take(Math.Clamp(take, 1, 501))
            .Include(order => order.Lines)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return orders.Select(ToView).ToArray();
    }

    public async Task<CommerceOrderView?> GetOrderAsync(
        Guid orderId,
        string tenantKey,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.Orders.AsNoTracking()
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == orderId && item.TenantKey == tenantKey, cancellationToken);
        return order is null ? null : ToView(order);
    }

    public async Task<CommerceOrderView?> UpdateOrderStatusAsync(
        Guid orderId,
        string tenantKey,
        string status,
        string expectedCurrentStatus,
        string? actorUserId = null,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        var normalized = CommerceOrderStatusPolicy.Normalize(status);
        var expected = CommerceOrderStatusPolicy.Normalize(expectedCurrentStatus);
        if (normalized is not ("pending" or "confirmed" or "shipped" or "cancelled"))
            return null;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.Orders
            .AsNoTracking()
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == orderId && item.TenantKey == tenantKey, cancellationToken);
        if (order is null)
            return null;

        if (!string.Equals(order.Status, expected, StringComparison.OrdinalIgnoreCase) ||
            !CommerceOrderStatusPolicy.CanTransition(expected, normalized))
            return null;

        // Cancelling publishes Commerce.OrderCancelled.v1 so Manufacturing releases the stock it
        // reserved; the event is written in the same transaction as the status change.
        var publishCancellation = normalized == "cancelled" && expected != "cancelled";
        var strategy = db.Database.CreateExecutionStrategy();
        var affected = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var rows = await db.Orders
                .Where(item => item.Id == orderId &&
                              item.TenantKey == tenantKey &&
                              item.Status == expected)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, normalized), cancellationToken);
            if (rows != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return rows;
            }

            await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), "order.status_changed",
                [new CommerceAuditChange("status", expected, normalized)], cancellationToken);

            // A shipped company order becomes an invoice in the company's receivables ledger.
            if (normalized == "shipped")
            {
                var shipped = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == orderId && x.TenantKey == tenantKey, cancellationToken);
                var shippedAt = DateTimeOffset.UtcNow;
                await CommerceCreditGate.AddInvoiceForShippedOrderAsync(db, shipped, shippedAt, cancellationToken);
                // Plan 2.3: the move to "shipped" is the one point where Commerce marks an order as
                // shipped; tell Manufacturing in the same transaction so the recall report can name
                // the customers who received each lot.
                if (expected != "shipped")
                    await AddShippedOutboxAsync(db, shipped, order.Lines, shippedAt, actorUserId, cancellationToken);
            }

            if (publishCancellation)
            {
                var cancelled = new CommerceOrderCancelledV1(
                    Guid.NewGuid(),
                    1,
                    DateTimeOffset.UtcNow,
                    orderId,
                    tenantKey,
                    actorUserId);
                db.OutboxMessages.Add(new CommerceOutboxMessageEntity
                {
                    Id = cancelled.EventId,
                    Type = CommerceMessagingContract.OrderCancelledRoutingKey,
                    Content = JsonSerializer.Serialize(cancelled),
                    OccurredAt = cancelled.OccurredAt,
                    Status = OutboxStatus.Pending,
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return rows;
        });
        if (affected != 1)
            return null;

        var updated = await db.Orders.AsNoTracking()
            .Include(item => item.Lines)
            .SingleAsync(item => item.Id == orderId && item.TenantKey == tenantKey, cancellationToken);
        return ToView(updated);
    }

    /// <summary>
    /// Writes Commerce.OrderShipped.v1. The event id is derived from the order, so a replayed
    /// transition (which the status check already prevents) could never publish twice.
    /// </summary>
    internal static async Task AddShippedOutboxAsync(
        CommerceDbContext db,
        CommerceOrderEntity order,
        IReadOnlyList<CommerceOrderLineEntity> lines,
        DateTimeOffset shippedAt,
        string? actorUserId,
        CancellationToken cancellationToken)
    {
        var eventId = CommerceIdempotency.DeriveId("order-shipped", order.TenantKey, "order", order.Id.ToString("D"));
        if (await db.OutboxMessages.AnyAsync(x => x.Id == eventId, cancellationToken))
            return;

        string customerId;
        string? customerName = null;
        if (order.OrganizationId is { } organizationId)
        {
            customerId = organizationId.ToString("D");
            customerName = await db.BuyerOrganizations.AsNoTracking()
                .Where(x => x.Id == organizationId && x.TenantKey == order.TenantKey)
                .Select(x => x.LegalName)
                .SingleOrDefaultAsync(cancellationToken);
        }
        else
        {
            customerId = order.BuyerUserId;
        }

        if (string.IsNullOrWhiteSpace(customerName))
        {
            var profile = await db.Profiles.AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantKey == order.TenantKey && x.UserId == order.BuyerUserId, cancellationToken);
            customerName = !string.IsNullOrWhiteSpace(profile?.CompanyName) ? profile.CompanyName
                : !string.IsNullOrWhiteSpace(profile?.DisplayName) ? profile.DisplayName
                : order.BuyerUserId;
        }

        var shipped = new CommerceOrderShippedV1(
            eventId,
            1,
            shippedAt,
            order.Id,
            order.TenantKey,
            order.Id.ToString("N")[..8].ToUpperInvariant(),
            customerId,
            customerName.Trim(),
            order.BuyerUserId,
            order.OrganizationId,
            ShipToSummary(order),
            shippedAt,
            lines.OrderBy(line => line.Id)
                .Select(line => new CommerceOrderShippedLineV1(line.Sku, line.Quantity, string.IsNullOrEmpty(line.Uom) ? null : line.Uom))
                .ToArray(),
            string.IsNullOrWhiteSpace(order.PoNumber) ? null : order.PoNumber.Trim(),
            actorUserId);
        db.OutboxMessages.Add(new CommerceOutboxMessageEntity
        {
            Id = shipped.EventId,
            Type = CommerceMessagingContract.OrderShippedRoutingKey,
            Content = JsonSerializer.Serialize(shipped),
            OccurredAt = shipped.OccurredAt,
            Status = OutboxStatus.Pending,
        });
    }

    /// <summary>The delivery address, with the checkout province appended when the address text does not name it.</summary>
    private static string? ShipToSummary(CommerceOrderEntity order)
    {
        var address = order.DeliveryAddress.Trim();
        var province = order.ShippingProvince.Trim();
        if (province.Length > 0 && !address.Contains(province, StringComparison.OrdinalIgnoreCase))
            address = address.Length == 0 ? province : $"{address}, {province}";
        return address.Length == 0 ? null : address;
    }

    private static CommerceOrderView ToView(CommerceOrderEntity order) =>
        new(
            order.Id,
            order.TenantKey,
            order.BuyerUserId,
            order.Status,
            order.TotalAmount,
            order.CreatedAt,
            order.Lines
                .OrderBy(line => line.Id)
                .Select(line => new CommerceOrderLineSnapshot(
                    line.ProductId,
                    line.Sku,
                    line.Name,
                    line.Quantity,
                    line.UnitPrice,
                    string.IsNullOrEmpty(line.Uom) ? null : line.Uom))
                .ToArray(),
            order.FulfillmentStatus,
            order.FulfillmentReason,
            order.FulfillmentUpdatedAt,
            order.Currency,
            order.VatRate,
            order.VatAmount,
            new CommerceOrderPurchaseDetails(order.PoNumber, order.DeliveryAddress, order.DeliveryNote),
            order.OrganizationId,
            order.RequiredApprovals,
            order.ApprovalStatus,
            new CommerceOrderDelivery(order.ShippingFee, order.ShippingProvince, order.PaymentMethod, order.TermsVersion));

    public Task<IReadOnlyList<CommerceOrderView>> GetOrdersScopedPageAsync(
        string tenantKey,
        CommerceRecordScope scope,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        GetOrdersFilteredPageAsync(tenantKey, scope, CommerceOrderFilter.None, skip, take, cancellationToken);

    public async Task<IReadOnlyList<CommerceOrderView>> GetOrdersFilteredPageAsync(
        string tenantKey,
        CommerceRecordScope scope,
        CommerceOrderFilter filter,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Orders.AsNoTracking().Where(order => order.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            var status = filter.Status.Trim().ToLowerInvariant();
            query = query.Where(order => order.Status == status);
        }
        if (filter.From is { } from) query = query.Where(order => order.CreatedAt >= from);
        if (filter.To is { } to) query = query.Where(order => order.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            var escaped = term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            var pattern = "%" + escaped + "%";
            var idPrefix = escaped.ToLowerInvariant() + "%";
            query = query.Where(order =>
                EF.Functions.Like(order.Id.ToString(), idPrefix, @"\") ||
                EF.Functions.ILike(order.PoNumber, pattern, @"\") ||
                order.BuyerUserId == term);
        }
        if (scope.OrganizationId is { } organizationId)
            query = query.Where(order => order.OrganizationId == organizationId);
        else if (!string.IsNullOrWhiteSpace(scope.BuyerUserId))
            query = query.Where(order => order.BuyerUserId == scope.BuyerUserId);
        if (scope.PersonalOnly)
            query = query.Where(order => order.OrganizationId == null);
        var orders = await query
            .OrderByDescending(order => order.CreatedAt).ThenByDescending(order => order.Id)
            .Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 501))
            .Include(order => order.Lines).AsSplitQuery()
            .ToListAsync(cancellationToken);
        return orders.Select(ToView).ToArray();
    }
}

public sealed class PostgresCommerceCatalogPersistence(IDbContextFactory<CommerceDbContext> dbFactory) : ICommerceCatalogPersistence
{
    public async Task<IReadOnlyList<CommerceProductSnapshot>> GetProductsAsync(string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var products = await db.Products.AsNoTracking().Where(x => x.TenantKey == tenantKey && x.IsActive).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        return products.Select(ToSnapshot).ToArray();
    }

    public async Task<IReadOnlyList<CommerceProductSnapshot>> GetAllProductsAsync(string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var products = await db.Products.AsNoTracking().Where(x => x.TenantKey == tenantKey).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        return products.Select(ToSnapshot).ToArray();
    }

    public async Task SaveProductsAsync(IReadOnlyList<CommerceProductSnapshot> products, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var product in products)
        {
            // ADR 019 P0: look the row up by Id AND tenant. A product id of another tenant is
            // never loaded and re-keyed; it can only collide on insert (primary key).
            var tenantKey = CommerceTenantGuard.Require(product.TenantKey, nameof(products));
            var entity = await db.Products.SingleOrDefaultAsync(x => x.Id == product.Id && x.TenantKey == tenantKey, cancellationToken);
            if (entity is not null && CommerceExpectedVersion.For(entity.Id) is { } expectedVersion)
                db.Entry(entity).Property(x => x.Version).OriginalValue = expectedVersion;
            var before = entity is null ? null : AuditValues(entity);
            if (entity is null)
            {
                entity = new CommerceProductEntity { Id = product.Id, TenantKey = tenantKey };
                db.Products.Add(entity);
            }
            entity.Sku = product.Sku.Trim();
            entity.Name = product.Name.Trim();
            entity.Description = product.Description.Trim();
            entity.UnitPrice = product.UnitPrice;
            entity.WholesaleUnitPrice = product.WholesaleUnitPrice;
            entity.MinOrderQty = Math.Max(1, product.MinOrderQty);
            entity.SupportsPrivateLabel = product.SupportsPrivateLabel;
            entity.SupportsExport = product.SupportsExport;
            entity.Category = product.Category.Trim();
            entity.PackSize = product.PackSize.Trim();
            entity.ImageUrl = product.ImageUrl.Trim();
            entity.GalleryImageUrls = (product.GalleryImageUrls ?? [])
                .Select(url => url.Trim())
                .Where(url => url.Length > 0)
                .ToArray();
            entity.IsActive = product.IsActive;
            entity.SalesUomCode = product.SalesUomCode.Trim().ToLowerInvariant();
            // A save without a label (older clients, seeding) keeps the label already stored.
            if (product.FoodLabel is { } label)
                entity.FoodLabelJson = JsonSerializer.Serialize(label.Trimmed());

            var changes = CommerceAuditWriter.Diff(before, AuditValues(entity));
            if (changes.Count > 0)
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "product", entity.Id.ToString("D"),
                    before is null ? "product.created" : "product.updated", changes, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        });
    }

    private static Dictionary<string, object?> AuditValues(CommerceProductEntity x) => new()
    {
        ["sku"] = x.Sku,
        ["name"] = x.Name,
        ["unitPrice"] = x.UnitPrice,
        ["wholesaleUnitPrice"] = x.WholesaleUnitPrice,
        ["minOrderQty"] = x.MinOrderQty,
        ["isActive"] = x.IsActive,
        ["salesUomCode"] = x.SalesUomCode,
        ["supportsPrivateLabel"] = x.SupportsPrivateLabel,
        ["supportsExport"] = x.SupportsExport,
        ["category"] = x.Category,
        ["packSize"] = x.PackSize,
    };

    private static CommerceProductSnapshot ToSnapshot(CommerceProductEntity x) => new(
        x.Id, x.TenantKey, x.Sku, x.Name, x.Description, x.UnitPrice, x.WholesaleUnitPrice, x.MinOrderQty,
        x.SupportsPrivateLabel, x.SupportsExport, x.Category, x.PackSize, x.ImageUrl, x.GalleryImageUrls, x.IsActive, x.SalesUomCode, x.Version,
        string.IsNullOrEmpty(x.FoodLabelJson) ? null : JsonSerializer.Deserialize<CommerceFoodLabel>(x.FoodLabelJson));
}

public sealed class PostgresCommerceCartPersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceCartPersistence
{
    public async Task<CommerceCartSnapshot> GetCartAsync(
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var cart = await db.Carts.AsNoTracking()
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.TenantKey == tenantKey && item.UserId == userId, cancellationToken);
        return cart is null
            ? new CommerceCartSnapshot(tenantKey, userId, [])
            : new CommerceCartSnapshot(
                cart.TenantKey,
                cart.UserId,
                cart.Lines.Select(line => new CommerceCartLineSnapshot(line.ProductId, line.Quantity)).ToArray());
    }

    public async Task SaveCartAsync(
        CommerceCartSnapshot cart,
        CancellationToken cancellationToken = default)
    {
        CommerceTenantGuard.Require(cart.TenantKey, nameof(cart));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.Carts
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.TenantKey == cart.TenantKey && item.UserId == cart.UserId, cancellationToken);
        if (existing is null)
        {
            existing = new CommerceCartEntity
            {
                TenantKey = cart.TenantKey,
                UserId = cart.UserId,
            };
            db.Carts.Add(existing);
        }
        else
        {
            db.CartLines.RemoveRange(existing.Lines);
        }

        existing.UpdatedAt = DateTimeOffset.UtcNow;
        existing.Lines = cart.Lines
            .Where(line => line.Quantity > 0)
            .Select(line => new CommerceCartLineEntity
            {
                TenantKey = cart.TenantKey,
                UserId = cart.UserId,
                ProductId = line.ProductId,
                Quantity = Math.Min(line.Quantity, 999),
            })
            .ToList();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class PostgresCommerceProfilePersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceProfilePersistence
{
    public async Task<CommerceProfileSnapshot> GetProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var profile = await db.Profiles.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TenantKey == tenantKey && item.UserId == userId, cancellationToken);
        return profile is null
            ? new CommerceProfileSnapshot(tenantKey, userId, fallbackEmail.Split('@')[0], fallbackEmail, "", "", "standard")
            : ToSnapshot(profile);
    }

    public async Task SaveProfileAsync(
        CommerceProfileSnapshot profile,
        CancellationToken cancellationToken = default)
    {
        CommerceTenantGuard.Require(profile.TenantKey, nameof(profile));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var entity = await db.Profiles
            .SingleOrDefaultAsync(item => item.TenantKey == profile.TenantKey && item.UserId == profile.UserId, cancellationToken);
        var before = entity is null ? null : AuditValues(entity);
        if (entity is null)
        {
            entity = new CommerceProfileEntity
            {
                TenantKey = profile.TenantKey,
                UserId = profile.UserId,
            };
            db.Profiles.Add(entity);
        }

        entity.DisplayName = profile.DisplayName.Trim();
        entity.Email = profile.Email.Trim();
        entity.Phone = profile.Phone.Trim();
        entity.CompanyName = profile.CompanyName.Trim();
        entity.PriceTier = NormalizePriceTier(profile.PriceTier);
        entity.TaxCode = profile.TaxCode.Trim();
        entity.CompanyAddress = profile.CompanyAddress.Trim();
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        // Contact fields are personal data: record that they changed, not their values.
        var changes = CommerceAuditWriter.Diff(before, AuditValues(entity));
        if (changes.Count > 0)
            await CommerceAuditWriter.AppendAsync(db, entity.TenantKey, "buyer_profile", entity.UserId,
                before is null ? "buyer_profile.created" : "buyer_profile.updated", changes, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        });
    }

    public async Task<IReadOnlyList<CommerceProfileSnapshot>> ListProfilesAsync(
        string tenantKey,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Profiles.AsNoTracking().Where(item => item.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(search))
        {
            // Escape LIKE wildcards so a search for "50%" matches the text, not everything.
            var pattern = "%" + search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            query = query.Where(item =>
                EF.Functions.ILike(item.DisplayName, pattern, @"\") ||
                EF.Functions.ILike(item.Email, pattern, @"\") ||
                EF.Functions.ILike(item.CompanyName, pattern, @"\") ||
                item.UserId == search.Trim());
        }
        var rows = await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.UserId)
            .Skip(Math.Max(skip, 0))
            .Take(Math.Clamp(take, 1, 501))
            .ToListAsync(cancellationToken);
        return rows.Select(ToSnapshot).ToArray();
    }

    private static Dictionary<string, object?> AuditValues(CommerceProfileEntity x) => new()
    {
        ["priceTier"] = x.PriceTier,
        ["companyName"] = x.CompanyName,
        ["taxCode"] = x.TaxCode,
        ["companyAddress"] = x.CompanyAddress,
        ["contactHash"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{x.DisplayName}|{x.Email}|{x.Phone}")))[..16],
    };

    private static CommerceProfileSnapshot ToSnapshot(CommerceProfileEntity profile) =>
        new(profile.TenantKey, profile.UserId, profile.DisplayName, profile.Email, profile.Phone, profile.CompanyName, profile.PriceTier,
            profile.TaxCode, profile.CompanyAddress);

    private static string NormalizePriceTier(string? tier) =>
        tier?.Trim().ToLowerInvariant() switch
        {
            "wholesale" => "wholesale",
            "distributor" => "distributor",
            _ => "standard",
        };
}

public sealed class PostgresCommerceNotificationPersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceNotificationPersistence
{
    public async Task<IReadOnlyList<CommerceNotificationSnapshot>> GetNotificationsAsync(string tenantKey, string userId, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var items = await db.Notifications.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.UserId == userId)
            .OrderByDescending(x => x.CreatedAt)
            // The inbox shows recent activity; older notifications stay stored but are not listed.
            .Take(200)
            .ToListAsync(cancellationToken);
        return items.Select(ToSnapshot).ToArray();
    }

    public async Task SaveNotificationAsync(CommerceNotificationSnapshot notification, CancellationToken cancellationToken = default)
    {
        var tenantKey = CommerceTenantGuard.Require(notification.TenantKey, nameof(notification));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Notifications.SingleOrDefaultAsync(x => x.Id == notification.Id && x.TenantKey == tenantKey, cancellationToken);
        if (entity is null)
        {
            entity = new CommerceNotificationEntity { Id = notification.Id, TenantKey = tenantKey };
            db.Notifications.Add(entity);
        }
        entity.UserId = notification.UserId;
        entity.Title = notification.Title.Trim();
        entity.Message = notification.Message.Trim();
        entity.CreatedAt = notification.CreatedAt;
        entity.IsRead = notification.IsRead;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkAsReadAsync(Guid id, string tenantKey, string userId, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Notifications.SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey && x.UserId == userId, cancellationToken);
        if (entity is null) return;
        entity.IsRead = true;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static CommerceNotificationSnapshot ToSnapshot(CommerceNotificationEntity x) => new(x.Id, x.TenantKey, x.UserId, x.Title, x.Message, x.CreatedAt, x.IsRead);
}

public sealed class PostgresCommerceRfqPersistence(IDbContextFactory<CommerceDbContext> dbFactory) : ICommerceRfqPersistence
{
    public async Task SaveRfqAsync(CommerceRfqSnapshot rfq, CancellationToken cancellationToken = default)
    {
        var tenantKey = CommerceTenantGuard.Require(rfq.TenantKey, nameof(rfq));
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (await db.Rfqs.AnyAsync(x => x.Id == rfq.Id && x.TenantKey == tenantKey, cancellationToken)) return;
        db.Rfqs.Add(new CommerceRfqEntity
        {
            Id = rfq.Id, TenantKey = tenantKey, BuyerUserId = rfq.BuyerUserId, OrganizationId = rfq.OrganizationId, Status = CommerceRfqStatusPolicy.Normalize(rfq.Status),
            Message = rfq.Message.Trim(), QuotedTotal = rfq.QuotedTotal, OperatorNotes = rfq.OperatorNotes?.Trim(),
            CreatedAt = rfq.CreatedAt, RespondedAt = rfq.RespondedAt,
            Lines = rfq.Lines.Where(x => x.Quantity > 0).Select(x => new CommerceRfqLineEntity { Id = Guid.NewGuid(), TenantKey = tenantKey, RfqId = rfq.Id, ProductId = x.ProductId, Quantity = Math.Min(x.Quantity, 999999), Notes = x.Notes?.Trim() }).ToList()
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsAsync(string tenantKey, string? buyerUserId = null, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Rfqs.AsNoTracking().Include(x => x.Lines).Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(buyerUserId)) query = query.Where(x => x.BuyerUserId == buyerUserId);
        var items = await query.OrderByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);
        return items.Select(ToSnapshot).ToArray();
    }

    public async Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsPageAsync(string tenantKey, string? buyerUserId, int skip, int take, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Rfqs.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(buyerUserId)) query = query.Where(x => x.BuyerUserId == buyerUserId);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 501))
            .Include(x => x.Lines).AsSplitQuery()
            .ToListAsync(cancellationToken);
        return items.Select(ToSnapshot).ToArray();
    }

    public async Task<CommerceRfqSnapshot?> GetRfqAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var item = await db.Rfqs.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
        return item is null ? null : ToSnapshot(item);
    }

    public Task<CommerceRfqSnapshot?> UpdateRfqAsync(Guid id, string tenantKey, string status, decimal quotedTotal, string operatorNotes, CancellationToken cancellationToken = default) =>
        UpdateRfqQuoteAsync(id, tenantKey, status, quotedTotal, operatorNotes, null, cancellationToken);

    public async Task<CommerceRfqSnapshot?> UpdateRfqQuoteAsync(Guid id, string tenantKey, string status, decimal quotedTotal, string operatorNotes,
        IReadOnlyDictionary<Guid, decimal>? linePrices, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        var normalized = CommerceRfqStatusPolicy.Normalize(status);
        if (normalized is not ("quoted" or "declined" or "closed") || quotedTotal < 0) return null;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var item = await db.Rfqs.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey, cancellationToken);
            if (item is null) return null;
            if (CommerceExpectedVersion.For(item.Id) is { } expectedVersion)
                db.Entry(item).Property(x => x.Version).OriginalValue = expectedVersion;
            if (!CommerceRfqStatusPolicy.CanTransition(item.Status, normalized)) return null;
            var before = new Dictionary<string, object?> { ["status"] = item.Status, ["quotedTotal"] = item.QuotedTotal, ["operatorNotes"] = item.OperatorNotes };
            item.Status = normalized; item.QuotedTotal = quotedTotal; item.OperatorNotes = operatorNotes.Trim(); item.RespondedAt = DateTimeOffset.UtcNow;
            // A new quote replaces the line prices of the previous one (a total-only quote clears them).
            foreach (var line in item.Lines)
                line.QuotedUnitPrice = linePrices is not null && linePrices.TryGetValue(line.ProductId, out var price) ? price : null;
            item.RespondedBy = CommerceAuditContext.Actor;
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "rfq", item.Id.ToString("D"), "rfq.responded",
                CommerceAuditWriter.Diff(before, new Dictionary<string, object?> { ["status"] = item.Status, ["quotedTotal"] = item.QuotedTotal, ["operatorNotes"] = item.OperatorNotes }),
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ToSnapshot(item);
        });
    }

    public async Task SetRfqValidityAsync(Guid id, string tenantKey, DateTimeOffset? validUntil, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.Rfqs.Where(x => x.Id == id && x.TenantKey == tenantKey)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.ValidUntil, validUntil), cancellationToken);
    }

    public async Task<CommerceRfqSnapshot?> DecideRfqAsync(Guid id, string tenantKey, string buyerUserId, string decision, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        if (decision is not ("accepted" or "rejected")) return null;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var item = await db.Rfqs.Include(x => x.Lines)
                .SingleOrDefaultAsync(x => x.Id == id && x.TenantKey == tenantKey && x.BuyerUserId == buyerUserId, cancellationToken);
            if (item is null || item.Status != "quoted") return null;
            // An expired quote can no longer be accepted; rejecting it is still allowed.
            if (decision == "accepted" && item.ValidUntil is { } until && until <= now) return null;
            var before = item.Status;
            item.Status = decision;
            item.BuyerDecidedAt = now;
            item.BuyerDecidedBy = buyerUserId;
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "rfq", item.Id.ToString("D"), "rfq." + decision,
                [new CommerceAuditChange("status", before, decision)], cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ToSnapshot(item);
        });
    }

    private static CommerceRfqSnapshot ToSnapshot(CommerceRfqEntity x) => new(x.Id, x.TenantKey, x.BuyerUserId, x.Status, x.Message, x.QuotedTotal, x.OperatorNotes, x.CreatedAt, x.RespondedAt, x.Lines.Select(l => new CommerceRfqLineSnapshot(l.ProductId, l.Quantity, l.Notes, l.QuotedUnitPrice)).ToArray(), x.ValidUntil, x.BuyerDecidedAt, x.OrganizationId, x.Version, x.OrderId);

    public async Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsScopedPageAsync(string tenantKey, CommerceRecordScope scope, int skip, int take, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Rfqs.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (scope.OrganizationId is { } organizationId) query = query.Where(x => x.OrganizationId == organizationId);
        else if (!string.IsNullOrWhiteSpace(scope.BuyerUserId)) query = query.Where(x => x.BuyerUserId == scope.BuyerUserId);
        if (scope.PersonalOnly) query = query.Where(x => x.OrganizationId == null);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 501))
            .Include(x => x.Lines).AsSplitQuery()
            .ToListAsync(cancellationToken);
        return items.Select(ToSnapshot).ToArray();
    }
}

public static class CommerceInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddCommerceInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var connection = configuration.GetConnectionString("CommerceDb");
        if (string.IsNullOrWhiteSpace(connection))
        {
            if (!environment.IsDevelopment()
                && !string.Equals(environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "CommerceDb connection string is required outside Development or Testing.");
            }

            services.AddSingleton<ICommerceOrderPersistence, InMemoryCommerceOrderPersistence>();
            services.AddSingleton<ICommerceCatalogPersistence, InMemoryCommerceCatalogPersistence>();
            services.AddSingleton<ICommerceCartPersistence, InMemoryCommerceCartPersistence>();
            services.AddSingleton<ICommerceProfilePersistence, InMemoryCommerceProfilePersistence>();
            services.AddSingleton<ICommerceNotificationPersistence, InMemoryCommerceNotificationPersistence>();
            services.AddSingleton<ICommerceRfqPersistence, InMemoryCommerceRfqPersistence>();
            services.AddSingleton<ICommerceManufacturingSync, InMemoryCommerceManufacturingSync>();
            services.AddSingleton<His.Hope.CommerceService.Application.Organizations.ICommerceOrganizationPersistence, InMemoryCommerceOrganizationPersistence>();
            return services;
        }

        services.AddHttpContextAccessor();
        services.AddSingleton<CommerceTenantIntegrityInterceptor>();
        // ADR 019 P1: TenantRls:Enabled adds the app.tenant_key connection interceptor; when it
        // is false (default) UseHisHopeTenantRls is a no-op and nothing changes at runtime.
        services.AddHisHopeTenantRls(configuration);
        services.AddHisHopeTenantAwareDbContextFactory<CommerceDbContext>(
            "commerce",
            (sp, builder, connectionString, connectionName) =>
                builder.UseHisHopeNpgsql(
                    sp,
                    sp.GetRequiredService<IConfiguration>(),
                    connectionString,
                    connectionName,
                    b => b.MigrationsAssembly(typeof(CommerceDbContext).Assembly.GetName().Name))
                    .AddInterceptors(sp.GetRequiredService<CommerceTenantIntegrityInterceptor>())
                    .UseHisHopeTenantRls(sp));
        services.AddSingleton<ICommerceDbContextFactory>(sp =>
            new CommerceDbContextFactoryBridge(sp.GetRequiredService<IHisHopeDbContextFactory<CommerceDbContext>>()));
        services.AddSingleton<ICommerceOrderPersistence, PostgresCommerceOrderPersistence>();
        services.AddSingleton<ICommerceCatalogPersistence, PostgresCommerceCatalogPersistence>();
        services.AddSingleton<ICommerceCartPersistence, PostgresCommerceCartPersistence>();
        services.AddSingleton<ICommerceProfilePersistence, PostgresCommerceProfilePersistence>();
        services.AddSingleton<ICommerceNotificationPersistence, PostgresCommerceNotificationPersistence>();
        services.AddSingleton<ICommerceRfqPersistence, PostgresCommerceRfqPersistence>();
        services.AddSingleton<ICommerceManufacturingSync, PostgresCommerceManufacturingSync>();
        services.AddSingleton<CommerceShipmentWorkflow>();
        services.AddSingleton<CommerceAuditReader>();
        services.AddSingleton<His.Hope.CommerceService.Application.Organizations.ICommerceOrganizationPersistence, PostgresCommerceOrganizationPersistence>();
        services.AddSingleton<CommerceOrganizationBackfill>();
        services.AddSingleton<CommerceReceivablesStore>();
        services.AddSingleton<CommerceBankStatementImport>();
        services.AddSingleton<CommercePersonalData>();
        services.AddOptions<CommerceRetentionOptions>().Bind(configuration.GetSection(CommerceRetentionOptions.SectionName));
        services.AddSingleton<CommerceComplaintStore>();
        services.AddHostedService<CommerceRetentionWorker>();
        services.AddSingleton<CommerceAccountingExport>();
        // MISA AMIS Kế toán + meInvoice (Commerce:Misa, off by default).
        services.AddOptions<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaOptions>()
            .Bind(configuration.GetSection(His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaOptions.SectionName));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, TimeProvider.System);
        services.AddHttpClient(His.Hope.CommerceService.Infrastructure.Accounting.MisaAmisClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(60));
        services.AddHttpClient(His.Hope.CommerceService.Infrastructure.Accounting.MeInvoiceClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(90));
        services.AddSingleton<His.Hope.CommerceService.Infrastructure.Accounting.MisaAmisClient>();
        services.AddSingleton<His.Hope.CommerceService.Infrastructure.Accounting.MeInvoiceClient>();
        services.AddSingleton<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSync>();
        services.AddHostedService<His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSyncWorker>();
        services.AddHostedService<CommerceApprovalExpiryWorker>();
        // Plan 2.8: read-only cross-tenant login for retention tenant discovery (TenantRls:CrossTenantVaultRole,
        // or the static TenantRls:CrossTenantConnectionName); never used for tenant work.
        services.AddHisHopeTenantRlsCrossTenantDbContextFactory<CommerceDbContext>(
            "commerce",
            npgsql => npgsql.MigrationsAssembly(typeof(CommerceDbContext).Assembly.GetName().Name));
        services.AddSingleton(sp => new CommerceRetentionPurge(
            sp.GetRequiredService<IHisHopeDbContextFactory<CommerceDbContext>>(),
            sp.GetRequiredService<IOptions<TenantRlsOptions>>(),
            sp.GetService<His.Hope.AspNetCore.Tenancy.ITenantPlacementRegistry>(),
            sp.GetRequiredService<ILogger<CommerceRetentionPurge>>(),
            sp.GetService<TenantRlsCrossTenantDbContextFactory<CommerceDbContext>>()));
        services.AddSingleton<His.Hope.CommerceService.Application.Organizations.ICommerceOrderApprovalPersistence, PostgresCommerceOrderApprovalPersistence>();
        services.AddHostedService<Messaging.PaymentCapturedShipmentConsumer>();
        services.AddHostedService<Messaging.PaymentAuthorizedCaptureConsumer>();
        services.AddHostedService<Messaging.CommerceOutboxDispatcher>();
        services.AddHostedService<Messaging.ManufacturingEventsConsumer>();
        return services;
    }

    public static async Task MigrateCommerceDatabaseAsync(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var factory = scope.ServiceProvider.GetService<ICommerceDbContextFactory>();
        if (factory is null)
            return;

        var tenantRls = scope.ServiceProvider.GetRequiredService<IOptions<TenantRlsOptions>>().Value;
        tenantRls.Validate();
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("His.Hope.CommerceService.DatabaseMigrations");
        foreach (var connectionName in factory.GetRegisteredConnectionNames())
        {
            await using var db = await factory.CreateDbContextForConnectionAsync(connectionName);
            await db.Database.MigrateAsync();
            MigrationSchemaVerifier.Verify(db, "CommerceService");
            // ADR 019 P1 RLS switch: migrations only create the policies; this makes ENABLE/FORCE
            // on every tenant-scoped table match TenantRls:Enforce (default: TenantRls:Enabled),
            // and turns RLS off again when the flag is false.
            await TenantRlsStateApplier.ApplyAsync(db, tenantRls.EnforceEffective, tenantRls.CrossTenantRole, logger);
        }
    }
}
