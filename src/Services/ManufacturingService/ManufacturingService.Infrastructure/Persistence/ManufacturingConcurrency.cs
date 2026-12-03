using System.Globalization;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

/// <summary>
/// Plan 2.6: optimistic concurrency for the Manufacturing records people edit.
/// </summary>
/// <remarks>
/// <para>The token is PostgreSQL's <c>xmin</c> system column (a <c>uint</c>
/// <c>RowVersion</c> on the entity, no physical column). Every EF update of these entities runs
/// <c>UPDATE ... WHERE xmin = @loaded</c>, so a write that lost a race fails with
/// <see cref="DbUpdateConcurrencyException"/>, which the API returns as 409
/// <c>concurrency_conflict</c>.</para>
/// <para>HTTP contract: DTOs carry <c>rowVersion</c> and single-record responses an <c>ETag</c>
/// header with the same value in quotes. A client sends it back as <c>If-Match</c> on the
/// record's update endpoints. A request without <c>If-Match</c> (or with <c>*</c>) is not
/// checked against a client version, so older clients keep working.</para>
/// </remarks>
public static class ManufacturingConcurrency
{
    /// <summary>Route collection segment (as in <c>/purchase-orders/{id}</c>) to entity type.</summary>
    public static IReadOnlyDictionary<string, Type> Resources { get; } = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
    {
        ["lots"] = typeof(ManufacturingLotEntity),
        ["production-orders"] = typeof(ManufacturingProductionOrderEntity),
        ["production-batches"] = typeof(ManufacturingProductionBatchEntity),
        ["deviations"] = typeof(ManufacturingDeviationEntity),
        ["capas"] = typeof(ManufacturingCapaEntity),
        ["purchase-orders"] = typeof(ManufacturingPurchaseOrderEntity),
        ["recipes"] = typeof(ManufacturingRecipeEntity),
        ["product-specifications"] = typeof(ManufacturingProductSpecificationEntity),
        ["suppliers"] = typeof(ManufacturingSupplierEntity),
        ["quality-samples"] = typeof(ManufacturingQualitySampleEntity),
        ["maintenance-work-orders"] = typeof(ManufacturingMaintenanceWorkOrderEntity),
    };

    private const string ExpectationKey = "His.Hope.Manufacturing.ConcurrencyExpectation";

    internal static void ConfigureRowVersions(ModelBuilder modelBuilder)
    {
        foreach (var type in Resources.Values)
        {
            var entity = modelBuilder.Entity(type);
            var property = entity.Property<uint>(nameof(ManufacturingLotEntity.RowVersion))
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .IsRowVersion()
                .Metadata;
            // HisHopeDataConventions sets table-specific snake_case names, which win over
            // HasColumnName; xmin must be overridden for the table as well.
            property.SetColumnName("xmin", StoreObjectIdentifier.Table(entity.Metadata.GetTableName()!, entity.Metadata.GetSchema()));
        }
    }

    public static string Format(uint rowVersion) => rowVersion.ToString(CultureInfo.InvariantCulture);

    /// <summary>The <c>ETag</c> header value of a row version: the version in double quotes.</summary>
    public static string ToETag(uint rowVersion) => $"\"{Format(rowVersion)}\"";

    /// <summary>Parses an <c>If-Match</c> value: <c>"123"</c>, <c>W/"123"</c> or <c>123</c>. One version only.</summary>
    public static bool TryParseIfMatch(string? value, out uint rowVersion)
    {
        rowVersion = 0;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Contains(','))
            return false;
        if (text.StartsWith("W/", StringComparison.Ordinal))
            text = text[2..];
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1];
        return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out rowVersion);
    }

    /// <summary>
    /// Records the version the client expects for this request, so the first save that updates
    /// the record also verifies the version it loaded (closing the gap after the endpoint pre-check).
    /// </summary>
    public static void Expect(HttpContext httpContext, Type entityType, Guid id, uint rowVersion) =>
        httpContext.Items[ExpectationKey] = new Expectation(entityType, id, rowVersion);

    internal static Expectation? CurrentExpectation(HttpContext? httpContext) =>
        httpContext?.Items.TryGetValue(ExpectationKey, out var value) == true ? value as Expectation : null;

    internal sealed class Expectation(Type entityType, Guid id, uint rowVersion)
    {
        public Type EntityType { get; } = entityType;
        public Guid Id { get; } = id;
        public uint RowVersion { get; } = rowVersion;
        public bool Verified { get; set; }
    }
}

/// <summary>Reads the current row version of a record for the API's <c>If-Match</c> pre-check.</summary>
public sealed class ManufacturingRowVersionStore(IManufacturingDbContextFactory dbFactory)
{
    public async Task<uint?> GetRowVersionAsync(Type entityType, Guid id, string tenantKey, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(tenantKey, cancellationToken);
        return entityType.Name switch
        {
            nameof(ManufacturingLotEntity) => await Query<ManufacturingLotEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingProductionOrderEntity) => await Query<ManufacturingProductionOrderEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingProductionBatchEntity) => await Query<ManufacturingProductionBatchEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingDeviationEntity) => await Query<ManufacturingDeviationEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingCapaEntity) => await Query<ManufacturingCapaEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingPurchaseOrderEntity) => await Query<ManufacturingPurchaseOrderEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingRecipeEntity) => await Query<ManufacturingRecipeEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingProductSpecificationEntity) => await Query<ManufacturingProductSpecificationEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingSupplierEntity) => await Query<ManufacturingSupplierEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingQualitySampleEntity) => await Query<ManufacturingQualitySampleEntity>(db, id, tenantKey, cancellationToken),
            nameof(ManufacturingMaintenanceWorkOrderEntity) => await Query<ManufacturingMaintenanceWorkOrderEntity>(db, id, tenantKey, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(entityType), entityType.Name, "Entity type has no row version."),
        };
    }

    private static Task<uint?> Query<T>(ManufacturingDbContext db, Guid id, string tenantKey, CancellationToken cancellationToken)
        where T : class =>
        db.Set<T>().AsNoTracking()
            .Where(x => EF.Property<Guid>(x, "Id") == id && EF.Property<string>(x, "TenantKey") == tenantKey)
            .Select(x => (uint?)EF.Property<uint>(x, "RowVersion"))
            .SingleOrDefaultAsync(cancellationToken);
}

/// <summary>
/// Plan 2.6: when the request carried <c>If-Match</c>, the first save that updates (or deletes)
/// that record must have loaded the version the client expects; otherwise it fails as a
/// concurrency conflict before anything is written. Later saves in the same request are not
/// re-checked, because the first save already moved the record to a new version.
/// </summary>
public sealed class ManufacturingConcurrencySaveChangesInterceptor(IHttpContextAccessor httpContextAccessor) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Verify(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Verify(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Verify(DbContext? context)
    {
        if (context is not ManufacturingDbContext)
            return;
        var expectation = ManufacturingConcurrency.CurrentExpectation(httpContextAccessor.HttpContext);
        if (expectation is null || expectation.Verified)
            return;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Metadata.ClrType != expectation.EntityType ||
                entry.State is not (EntityState.Modified or EntityState.Deleted) ||
                entry.Property("Id").CurrentValue is not Guid id || id != expectation.Id)
                continue;

            expectation.Verified = true;
            if (entry.Property("RowVersion").OriginalValue is uint loaded && loaded != expectation.RowVersion)
                throw new DbUpdateConcurrencyException(
                    $"{ManufacturingErrorCodes.ConcurrencyConflict}: {expectation.EntityType.Name} {id} changed after the client read it.");
            return;
        }
    }
}
