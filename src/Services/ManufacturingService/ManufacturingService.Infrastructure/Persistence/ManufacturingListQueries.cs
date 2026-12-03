using System.Runtime.CompilerServices;
using His.Hope.Contracts.Pagination;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.Persistence.Querying;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Plan 2.5 / 2.4: paged, searchable and exportable operator lists. Each list is one filtered
/// query with a stable order (natural order, then id) so pages never repeat or skip a row;
/// filtering, the <c>q</c> search (case-insensitive substring over codes, numbers, SKUs and
/// names), counting and paging all run in PostgreSQL. Related rows a DTO needs (batch operations,
/// PO lines and supplier, inspection results) are loaded for the current page or export chunk only.
/// </summary>
public sealed partial class PostgresManufacturingStore : IManufacturingListStore
{
    public Task<PagedResult<LotDto>> ListLotsAsync(string tenantKey, LotListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => Lots(db, tenantKey, filter, query.Search), MapLots, query, cancellationToken);

    public IAsyncEnumerable<LotDto> ExportLotsAsync(string tenantKey, LotListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => Lots(db, tenantKey, filter, null), MapLots, maxRows, cancellationToken);

    public Task<PagedResult<ProductionOrderDto>> ListProductionOrdersAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => ProductionOrders(db, tenantKey, filter, query.Search), MapProductionOrders, query, cancellationToken);

    public IAsyncEnumerable<ProductionOrderDto> ExportProductionOrdersAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => ProductionOrders(db, tenantKey, filter, null), MapProductionOrders, maxRows, cancellationToken);

    public Task<PagedResult<ProductionBatchDto>> ListProductionBatchesAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => ProductionBatches(db, tenantKey, filter, query.Search), MapProductionBatches, query, cancellationToken);

    public IAsyncEnumerable<ProductionBatchDto> ExportProductionBatchesAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => ProductionBatches(db, tenantKey, filter, null), MapProductionBatches, maxRows, cancellationToken);

    public Task<PagedResult<ManufacturingDeviationDto>> ListDeviationsAsync(string tenantKey, DeviationListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => Deviations(db, tenantKey, filter, query.Search), MapEach<ManufacturingDeviationEntity, ManufacturingDeviationDto>(ToDto), query, cancellationToken);

    public IAsyncEnumerable<ManufacturingDeviationDto> ExportDeviationsAsync(string tenantKey, DeviationListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => Deviations(db, tenantKey, filter, null), MapEach<ManufacturingDeviationEntity, ManufacturingDeviationDto>(ToDto), maxRows, cancellationToken);

    public Task<PagedResult<CapaDto>> ListCapasAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => Capas(db, tenantKey, filter, query.Search), MapEach<ManufacturingCapaEntity, CapaDto>(ToDto), query, cancellationToken);

    public IAsyncEnumerable<CapaDto> ExportCapasAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => Capas(db, tenantKey, filter, null), MapEach<ManufacturingCapaEntity, CapaDto>(ToDto), maxRows, cancellationToken);

    public Task<PagedResult<PurchaseOrderDto>> ListPurchaseOrdersAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => PurchaseOrders(db, tenantKey, filter, query.Search), MapPurchaseOrders, query, cancellationToken);

    public IAsyncEnumerable<PurchaseOrderDto> ExportPurchaseOrdersAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => PurchaseOrders(db, tenantKey, filter, null), MapPurchaseOrders, maxRows, cancellationToken);

    public Task<PagedResult<QualityInspectionDto>> ListQualityInspectionsAsync(string tenantKey, QualityInspectionListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db => QualityInspections(db, tenantKey, filter, query.Search), MapQualityInspections, query, cancellationToken);

    public IAsyncEnumerable<QualityInspectionDto> ExportQualityInspectionsAsync(string tenantKey, QualityInspectionListFilter filter, int maxRows, CancellationToken cancellationToken) =>
        ManufacturingListReader.StreamAsync(dbFactory, db => QualityInspections(db, tenantKey, filter, null), MapQualityInspections, maxRows, cancellationToken);

    public Task<PagedResult<SupplierDto>> ListSuppliersAsync(string tenantKey, ActiveListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.Suppliers.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (filter.Active.HasValue) rows = rows.Where(x => x.Active == filter.Active.Value);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.Code, p) || EF.Functions.ILike(x.Name, p) || EF.Functions.ILike(x.LegalName!, p));
            return rows.OrderBy(x => x.Code).ThenBy(x => x.Id);
        }, MapEach<ManufacturingSupplierEntity, SupplierDto>(ManufacturingProcurementStore.ToDto), query, cancellationToken);

    public Task<PagedResult<SupplierRfqDto>> ListSupplierRfqsAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.SupplierRfqs.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.RfqNumber, p) || EF.Functions.ILike(x.MaterialSku, p));
            return rows.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
        }, MapEach<ManufacturingSupplierRfqEntity, SupplierRfqDto>(x => new SupplierRfqDto(x.Id, x.TenantKey, x.RfqNumber, x.MaterialSku, x.Quantity, x.Uom, x.Status, x.NeededBy, x.CreatedAt)), query, cancellationToken);

    public Task<PagedResult<RecipeDto>> ListRecipesAsync(string tenantKey, RecipeListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.Recipes.AsNoTracking().Include(x => x.Components).Where(x => x.TenantKey == tenantKey);
            if (!string.IsNullOrWhiteSpace(filter.ProductSku)) rows = rows.Where(x => x.ProductSku == filter.ProductSku);
            if (filter.Active.HasValue) rows = rows.Where(x => x.Active == filter.Active.Value);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.ProductSku, p) || EF.Functions.ILike(x.ProcessStep, p));
            return rows.OrderByDescending(x => x.ProductSku).ThenByDescending(x => x.Version).ThenBy(x => x.Id);
        }, MapEach<ManufacturingRecipeEntity, RecipeDto>(ToDto), query, cancellationToken);

    public Task<PagedResult<ProductSpecificationDto>> ListProductSpecificationsAsync(string tenantKey, ProductSpecificationListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.ProductSpecifications.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (!string.IsNullOrWhiteSpace(filter.ProductSku)) rows = rows.Where(x => x.ProductSku == filter.ProductSku);
            if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.ProductSku, p) || EF.Functions.ILike(x.Packaging, p));
            return rows.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
        }, MapEach<ManufacturingProductSpecificationEntity, ProductSpecificationDto>(ToDto), query, cancellationToken);

    public Task<PagedResult<QualitySampleDto>> ListQualitySamplesAsync(string tenantKey, QualitySampleListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.QualitySamples.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (filter.InspectionId.HasValue) rows = rows.Where(x => x.InspectionId == filter.InspectionId.Value);
            if (!string.IsNullOrWhiteSpace(filter.Disposition)) rows = rows.Where(x => x.Disposition == filter.Disposition);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.SampleCode, p) || EF.Functions.ILike(x.CollectedBy, p)
                    || db.Lots.Any(lot => lot.Id == x.LotId && lot.TenantKey == tenantKey && EF.Functions.ILike(lot.LotCode, p)));
            return rows.OrderByDescending(x => x.CollectedAt).ThenBy(x => x.Id);
        }, MapEach<ManufacturingQualitySampleEntity, QualitySampleDto>(ToDto), query, cancellationToken);

    public Task<PagedResult<MaintenanceWorkOrderDto>> ListMaintenanceWorkOrdersAsync(string tenantKey, MaintenanceWorkOrderListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.MaintenanceWorkOrders.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (filter.MachineId.HasValue) rows = rows.Where(x => x.MachineId == filter.MachineId.Value);
            if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.MaintenanceType, p) || EF.Functions.ILike(x.AssignedTo!, p)
                    || db.Machines.Any(m => m.Id == x.MachineId && m.TenantKey == tenantKey && (EF.Functions.ILike(m.Code, p) || EF.Functions.ILike(m.Name, p))));
            return rows.OrderBy(x => x.DueAt).ThenBy(x => x.Id);
        }, MapEach<ManufacturingMaintenanceWorkOrderEntity, MaintenanceWorkOrderDto>(ToDto), query, cancellationToken);

    public Task<PagedResult<MachineDto>> ListMachinesAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.Machines.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.Code, p) || EF.Functions.ILike(x.Name, p));
            return rows.OrderBy(x => x.Code).ThenBy(x => x.Id);
        }, MapEach<ManufacturingMachineEntity, MachineDto>(ToDto), query, cancellationToken);

    public Task<PagedResult<MaterialDto>> ListMaterialsAsync(string tenantKey, MaterialListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.Materials.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (!string.IsNullOrWhiteSpace(filter.MaterialType)) rows = rows.Where(x => x.MaterialType == filter.MaterialType);
            if (filter.Active.HasValue) rows = rows.Where(x => x.Active == filter.Active.Value);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.Sku, p) || EF.Functions.ILike(x.Name, p));
            return rows.OrderBy(x => x.Sku).ThenBy(x => x.Id);
        }, MapEach<ManufacturingMaterialEntity, MaterialDto>(x => new MaterialDto(x.Id, x.TenantKey, x.Sku, x.Name, x.BaseUomCode, x.MaterialType, x.Active, x.CreatedAt)), query, cancellationToken);

    public Task<PagedResult<ProductDto>> ListProductsAsync(string tenantKey, ActiveListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.Products.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (filter.Active.HasValue) rows = rows.Where(x => x.Active == filter.Active.Value);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.Sku, p) || EF.Functions.ILike(x.Name, p));
            return rows.OrderBy(x => x.Sku).ThenBy(x => x.Id);
        }, MapEach<ManufacturingProductEntity, ProductDto>(x => new ProductDto(x.Id, x.TenantKey, x.Sku, x.Name, x.BaseUomCode, x.Active, x.CreatedAt)), query, cancellationToken);

    public Task<PagedResult<InventoryTransactionDto>> ListInventoryTransactionsAsync(string tenantKey, InventoryTransactionListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken) =>
        ManufacturingListReader.PageAsync(dbFactory, db =>
        {
            var rows = db.InventoryTransactions.AsNoTracking().Where(x => x.TenantKey == tenantKey);
            if (filter.LotId.HasValue) rows = rows.Where(x => x.LotId == filter.LotId.Value);
            if (!string.IsNullOrWhiteSpace(filter.TransactionType)) rows = rows.Where(x => x.TransactionType == filter.TransactionType);
            if (ManufacturingListReader.Pattern(query.Search) is { } p)
                rows = rows.Where(x => EF.Functions.ILike(x.TransactionType, p) || EF.Functions.ILike(x.FacilityId, p)
                    || db.Lots.Any(lot => lot.Id == x.LotId && lot.TenantKey == tenantKey && (EF.Functions.ILike(lot.LotCode, p) || EF.Functions.ILike(lot.Sku, p))));
            return rows.OrderByDescending(x => x.OccurredAt).ThenBy(x => x.Id);
        }, MapEach<ManufacturingInventoryTransactionEntity, InventoryTransactionDto>(x => new InventoryTransactionDto(x.Id, x.TenantKey, x.LotId, x.TransactionType, x.Quantity, x.Uom, x.FacilityId, x.StockStatus, x.CorrelationId, x.OccurredAt)), query, cancellationToken);

    private static IOrderedQueryable<ManufacturingLotEntity> Lots(ManufacturingDbContext db, string tenantKey, LotListFilter filter, string? search)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        var rows = db.Lots.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Sku)) rows = rows.Where(x => x.Sku == filter.Sku);
        if (!string.IsNullOrWhiteSpace(filter.Disposition)) rows = rows.Where(x => x.Disposition == filter.Disposition);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.LotCode, p) || EF.Functions.ILike(x.Sku, p));
        return rows.TagUseCase("Manufacturing.Lists.Lots").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingProductionOrderEntity> ProductionOrders(ManufacturingDbContext db, string tenantKey, StatusListFilter filter, string? search)
    {
        var rows = db.ProductionOrders.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.OrderNumber, p) || EF.Functions.ILike(x.ProductSku, p));
        return rows.TagUseCase("Manufacturing.Lists.ProductionOrders").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingProductionBatchEntity> ProductionBatches(ManufacturingDbContext db, string tenantKey, StatusListFilter filter, string? search)
    {
        var rows = db.ProductionBatches.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.BatchNumber, p)
                || db.ProductionOrders.Any(o => o.Id == x.ProductionOrderId && o.TenantKey == tenantKey && (EF.Functions.ILike(o.OrderNumber, p) || EF.Functions.ILike(o.ProductSku, p))));
        return rows.TagUseCase("Manufacturing.Lists.ProductionBatches").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingDeviationEntity> Deviations(ManufacturingDbContext db, string tenantKey, DeviationListFilter filter, string? search)
    {
        var rows = db.Deviations.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (filter.ProductionBatchId.HasValue) rows = rows.Where(x => x.ProductionBatchId == filter.ProductionBatchId.Value);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.Type, p) || EF.Functions.ILike(x.Description, p) || EF.Functions.ILike(x.RequestedBy, p)
                || db.ProductionBatches.Any(b => b.Id == x.ProductionBatchId && b.TenantKey == tenantKey && EF.Functions.ILike(b.BatchNumber, p)));
        return rows.TagUseCase("Manufacturing.Lists.Deviations").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingCapaEntity> Capas(ManufacturingDbContext db, string tenantKey, StatusListFilter filter, string? search)
    {
        var rows = db.Capas.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.Title, p) || EF.Functions.ILike(x.Owner, p));
        return rows.TagUseCase("Manufacturing.Lists.Capas").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingPurchaseOrderEntity> PurchaseOrders(ManufacturingDbContext db, string tenantKey, StatusListFilter filter, string? search)
    {
        var rows = db.PurchaseOrders.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.OrderNumber, p)
                || db.Suppliers.Any(s => s.Id == x.SupplierId && s.TenantKey == tenantKey && (EF.Functions.ILike(s.Code, p) || EF.Functions.ILike(s.Name, p))));
        return rows.TagUseCase("Manufacturing.Lists.PurchaseOrders").OrderByDescending(x => x.OrderedAt).ThenBy(x => x.Id);
    }

    private static IOrderedQueryable<ManufacturingQualityInspectionEntity> QualityInspections(ManufacturingDbContext db, string tenantKey, QualityInspectionListFilter filter, string? search)
    {
        var rows = db.QualityInspections.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (filter.LotId.HasValue) rows = rows.Where(x => x.LotId == filter.LotId.Value);
        if (!string.IsNullOrWhiteSpace(filter.Status)) rows = rows.Where(x => x.Status == filter.Status);
        if (ManufacturingListReader.Pattern(search) is { } p)
            rows = rows.Where(x => EF.Functions.ILike(x.Inspector, p) || EF.Functions.ILike(x.SpecificationReference!, p)
                || db.Lots.Any(lot => lot.Id == x.LotId && lot.TenantKey == tenantKey && (EF.Functions.ILike(lot.LotCode, p) || EF.Functions.ILike(lot.Sku, p))));
        return rows.TagUseCase("Manufacturing.Lists.QualityInspections").OrderByDescending(x => x.InspectedAt).ThenBy(x => x.Id);
    }

    private static ManufacturingListReader.Mapper<TEntity, TDto> MapEach<TEntity, TDto>(Func<TEntity, TDto> map) =>
        (_, rows, _) => Task.FromResult<IReadOnlyList<TDto>>(rows.Select(map).ToList());

    private static Task<IReadOnlyList<LotDto>> MapLots(ManufacturingDbContext db, IReadOnlyList<ManufacturingLotEntity> rows, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LotDto>>(rows.Select(ToDto).ToList());

    private static async Task<IReadOnlyList<ProductionOrderDto>> MapProductionOrders(ManufacturingDbContext db, IReadOnlyList<ManufacturingProductionOrderEntity> rows, CancellationToken cancellationToken)
    {
        var recipeIds = rows.Select(x => x.RecipeId).Distinct().ToArray();
        var recipes = await db.Recipes.AsNoTracking().Where(x => recipeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        return rows.Select(x => ManufacturingProductionStore.ToDto(x, recipes.GetValueOrDefault(x.RecipeId) ?? new ManufacturingRecipeEntity { Id = x.RecipeId })).ToList();
    }

    private static async Task<IReadOnlyList<ProductionBatchDto>> MapProductionBatches(ManufacturingDbContext db, IReadOnlyList<ManufacturingProductionBatchEntity> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(x => x.Id).ToArray();
        var operations = (await db.OperationExecutions.AsNoTracking().Where(x => ids.Contains(x.ProductionBatchId)).ToListAsync(cancellationToken)).ToLookup(x => x.ProductionBatchId);
        var inputs = (await db.ProductionBatchInputs.AsNoTracking().Where(x => ids.Contains(x.ProductionBatchId)).ToListAsync(cancellationToken)).ToLookup(x => x.ProductionBatchId);
        return rows.Select(x => ManufacturingProductionStore.ToDto(x, operations[x.Id], inputs[x.Id])).ToList();
    }

    private static async Task<IReadOnlyList<PurchaseOrderDto>> MapPurchaseOrders(ManufacturingDbContext db, IReadOnlyList<ManufacturingPurchaseOrderEntity> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(x => x.Id).ToArray();
        var lines = (await db.Set<ManufacturingPurchaseOrderLineEntity>().AsNoTracking()
            .Where(x => ids.Contains(x.PurchaseOrderId)).ToListAsync(cancellationToken)).ToLookup(x => x.PurchaseOrderId);
        var supplierIds = rows.Select(x => x.SupplierId).Distinct().ToArray();
        var suppliers = await db.Suppliers.AsNoTracking().Where(x => supplierIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        return rows.Select(x =>
        {
            x.Lines = lines[x.Id].ToList();
            var supplier = suppliers.GetValueOrDefault(x.SupplierId) ?? new ManufacturingSupplierEntity { Id = x.SupplierId };
            return ManufacturingProcurementStore.ToDto(x, supplier);
        }).ToList();
    }

    private static async Task<IReadOnlyList<QualityInspectionDto>> MapQualityInspections(ManufacturingDbContext db, IReadOnlyList<ManufacturingQualityInspectionEntity> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(x => x.Id).ToArray();
        var results = (await db.QualityTestResults.AsNoTracking().Where(x => ids.Contains(x.QualityInspectionId))
            .OrderBy(x => x.TestCode).ToListAsync(cancellationToken)).ToLookup(x => x.QualityInspectionId);
        return rows.Select(x => ToDto(x, results[x.Id].ToList())).ToList();
    }
}

/// <summary>Shared paging and streaming for <see cref="IManufacturingListStore"/>.</summary>
internal static class ManufacturingListReader
{
    /// <summary>Rows read per round trip while streaming an export.</summary>
    internal const int ExportChunkSize = 1000;

    internal delegate Task<IReadOnlyList<TDto>> Mapper<TEntity, TDto>(ManufacturingDbContext db, IReadOnlyList<TEntity> rows, CancellationToken cancellationToken);

    /// <summary>
    /// ILIKE pattern for a "contains" search, with <c>\</c>, <c>%</c> and <c>_</c> escaped so the
    /// text is matched literally (PostgreSQL's default LIKE escape is the backslash). Null when there is nothing to search.
    /// </summary>
    internal static string? Pattern(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return $"%{escaped}%";
    }

    internal static async Task<PagedResult<TDto>> PageAsync<TEntity, TDto>(
        IDbContextFactory<ManufacturingDbContext> dbFactory,
        Func<ManufacturingDbContext, IOrderedQueryable<TEntity>> source,
        Mapper<TEntity, TDto> map,
        ManufacturingListQuery query,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = source(db);
        if (!query.Paged)
        {
            var legacy = await rows.Take(query.PageSize).ToListAsync(cancellationToken);
            return new PagedResult<TDto>(await map(db, legacy, cancellationToken), legacy.Count, HisHopePaginationDefaults.FirstPage, query.PageSize);
        }

        var total = await rows.CountAsync(cancellationToken);
        var page = await rows.ApplyPage(query.Page, query.PageSize).ToListAsync(cancellationToken);
        return new PagedResult<TDto>(await map(db, page, cancellationToken), total, query.Page, query.PageSize);
    }

    /// <summary>
    /// Streams up to <paramref name="maxRows"/> rows in list order, reading <see cref="ExportChunkSize"/>
    /// rows at a time so an export never holds more than one chunk in memory.
    /// </summary>
    internal static async IAsyncEnumerable<TDto> StreamAsync<TEntity, TDto>(
        IDbContextFactory<ManufacturingDbContext> dbFactory,
        Func<ManufacturingDbContext, IOrderedQueryable<TEntity>> source,
        Mapper<TEntity, TDto> map,
        int maxRows,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = source(db);
        for (var offset = 0; offset < maxRows; offset += ExportChunkSize)
        {
            var take = Math.Min(ExportChunkSize, maxRows - offset);
            var chunk = await rows.Skip(offset).Take(take).ToListAsync(cancellationToken);
            foreach (var dto in await map(db, chunk, cancellationToken))
                yield return dto;
            if (chunk.Count < take) yield break;
        }
    }
}
