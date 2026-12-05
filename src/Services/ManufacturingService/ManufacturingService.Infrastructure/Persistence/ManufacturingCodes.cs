using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Domain;

/// <summary>
/// Identification settings of one tenant: the GS1 company prefix its product GTINs and site GLNs are
/// allocated from, and the company's own GLN. One row per tenant, created on first save.
/// </summary>
public sealed class ManufacturingTenantSettingsEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string? Gs1CompanyPrefix { get; set; }
    public string? Gs1CompanyGln { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    internal static void Configure(EntityTypeBuilder<ManufacturingTenantSettingsEntity> entity)
    {
        entity.ToTable("manufacturing_tenant_settings");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Gs1CompanyPrefix).HasMaxLength(12);
        entity.Property(x => x.Gs1CompanyGln).HasMaxLength(13);
        entity.HasIndex(x => x.TenantKey).IsUnique();
    }
}

/// <summary>The last number drawn per tenant, document type and month (<c>yyMM</c>) by the document number generator.</summary>
public sealed class ManufacturingDocumentSequenceEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string DocumentType { get; set; } = "";
    public string Period { get; set; } = "";
    public long LastValue { get; set; }

    internal static void Configure(EntityTypeBuilder<ManufacturingDocumentSequenceEntity> entity)
    {
        entity.ToTable("manufacturing_document_sequences");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
        entity.Property(x => x.DocumentType).HasMaxLength(40).IsRequired();
        entity.Property(x => x.Period).HasMaxLength(4).IsRequired();
        // The generator's INSERT ... ON CONFLICT targets this index, so it must stay unfiltered.
        entity.HasIndex(x => new { x.TenantKey, x.DocumentType, x.Period }).IsUnique();
    }
}

public sealed class ManufacturingCodeStore(IDbContextFactory<ManufacturingDbContext> dbFactory) : IManufacturingCodeStore
{
    /// <summary>Generated numbers that are already taken by a typed-in document are skipped, up to this many times.</summary>
    private const int MaxSkippedNumbers = 50;

    public Gs1SettingsDto GetGs1Settings(string tenantKey)
    {
        using var db = dbFactory.CreateDbContext();
        var row = db.TenantSettings.AsNoTracking().SingleOrDefault(x => x.TenantKey == tenantKey);
        return ToDto(tenantKey, row);
    }

    public (Gs1SettingsDto? Settings, string? Error) UpdateGs1Settings(string tenantKey, UpdateGs1SettingsRequest request, string actor)
    {
        var prefix = MasterDataCodePolicy.CompanyPrefix(request.CompanyPrefix);
        if (prefix.Error is not null) return (null, prefix.Error);
        // The company GLN is issued by the company itself, so it carries the prefix when one is set.
        var gln = MasterDataCodePolicy.IssuedGln(request.CompanyGln, prefix.Value);
        if (gln.Error is not null) return (null, gln.Error);

        using var db = dbFactory.CreateDbContext();
        var row = db.TenantSettings.SingleOrDefault(x => x.TenantKey == tenantKey);
        if (row is null)
        {
            row = new ManufacturingTenantSettingsEntity { Id = Guid.NewGuid(), TenantKey = tenantKey };
            db.TenantSettings.Add(row);
        }

        row.Gs1CompanyPrefix = prefix.Value;
        row.Gs1CompanyGln = gln.Value;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = actor;
        db.SaveChanges();
        return (ToDto(tenantKey, row), null);
    }

    public (Gs1GtinSuggestionDto? Suggestion, string? Error) SuggestProductGtin(string tenantKey)
    {
        using var db = dbFactory.CreateDbContext();
        var prefix = CompanyPrefix(db, tenantKey);
        if (prefix is null) return (null, MasterDataCodePolicy.CompanyPrefixNotConfigured);
        // Soft-deleted products keep their GTIN reserved: GS1 forbids re-using a withdrawn GTIN for years.
        var used = db.Products.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Gtin != null)
            .Select(x => x.Gtin)
            .ToList();
        var suggestion = Gs1Identifiers.SuggestNextGtin13(prefix, used);
        return suggestion is null
            ? (null, MasterDataCodePolicy.ItemReferencesExhausted)
            : (new Gs1GtinSuggestionDto(suggestion.Gtin, prefix, suggestion.ItemReference, suggestion.UsedCount, suggestion.Capacity), null);
    }

    public async Task<(DocumentNumberDto? Number, string? Error)> NextDocumentNumberAsync(string tenantKey, string documentType, CancellationToken cancellationToken)
    {
        var type = DocumentNumbering.Find(documentType);
        if (type is null) return (null, "invalid_document_type");
        var period = DocumentNumbering.Period(DateTimeOffset.UtcNow);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        for (var attempt = 0; attempt <= MaxSkippedNumbers; attempt++)
        {
            // One atomic statement: concurrent callers each get a different value.
            var values = await db.Database.SqlQueryRaw<long>(
                """
                INSERT INTO manufacturing_document_sequences (id, tenant_key, document_type, period, last_value)
                VALUES (gen_random_uuid(), {0}, {1}, {2}, 1)
                ON CONFLICT (tenant_key, document_type, period)
                DO UPDATE SET last_value = manufacturing_document_sequences.last_value + 1, updated_at = now()
                RETURNING last_value AS "Value"
                """,
                tenantKey, type.Key, period).ToListAsync(cancellationToken);
            var number = DocumentNumbering.Format(type.Prefix, period, values.Single());
            if (!await IsTakenAsync(db, tenantKey, type.Key, number, cancellationToken))
                return (new DocumentNumberDto(type.Key, type.Prefix, number), null);
        }

        return (null, "document_number_exhausted");
    }

    /// <summary>The tenant's GS1 company prefix, or null when none is configured.</summary>
    internal static string? CompanyPrefix(ManufacturingDbContext db, string tenantKey) =>
        db.TenantSettings.AsNoTracking().Where(x => x.TenantKey == tenantKey).Select(x => x.Gs1CompanyPrefix).SingleOrDefault();

    private static Task<bool> IsTakenAsync(ManufacturingDbContext db, string tenantKey, string documentType, string number, CancellationToken cancellationToken) =>
        documentType switch
        {
            "purchase-order" => db.PurchaseOrders.AnyAsync(x => x.TenantKey == tenantKey && x.OrderNumber == number, cancellationToken),
            "production-order" => db.ProductionOrders.AnyAsync(x => x.TenantKey == tenantKey && x.OrderNumber == number, cancellationToken),
            "production-batch" => db.ProductionBatches.AnyAsync(x => x.TenantKey == tenantKey && x.BatchNumber == number, cancellationToken),
            "supplier-rfq" => db.SupplierRfqs.AnyAsync(x => x.TenantKey == tenantKey && x.RfqNumber == number, cancellationToken),
            // CAPAs and deviations have no number column yet: nothing can collide.
            _ => Task.FromResult(false),
        };

    private static Gs1SettingsDto ToDto(string tenantKey, ManufacturingTenantSettingsEntity? row) =>
        new(tenantKey, row?.Gs1CompanyPrefix, row?.Gs1CompanyGln, row?.UpdatedAt, row?.UpdatedBy);
}
