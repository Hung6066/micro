using His.Hope.Contracts.Manufacturing;
using His.Hope.Contracts.Pagination;

namespace His.Hope.ManufacturingService.Application.Ports;

/// <summary>
/// Plan 2.5 (server-side paging and search) and 2.4 (export) for the main operator lists.
/// Every list is filtered, searched, ordered and paged in SQL with a stable order (the list's
/// natural order, then id). <see cref="ManufacturingListQuery.Paged"/> false keeps the legacy
/// shape: the first <see cref="ManufacturingListQuery.PageSize"/> rows and no count query.
/// Export methods stream at most <c>maxRows</c> rows in the same order as the list.
/// </summary>
public interface IManufacturingListStore
{
    Task<PagedResult<LotDto>> ListLotsAsync(string tenantKey, LotListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<LotDto> ExportLotsAsync(string tenantKey, LotListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<ProductionOrderDto>> ListProductionOrdersAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<ProductionOrderDto> ExportProductionOrdersAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<ProductionBatchDto>> ListProductionBatchesAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<ProductionBatchDto> ExportProductionBatchesAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<ManufacturingDeviationDto>> ListDeviationsAsync(string tenantKey, DeviationListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<ManufacturingDeviationDto> ExportDeviationsAsync(string tenantKey, DeviationListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<CapaDto>> ListCapasAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<CapaDto> ExportCapasAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<PurchaseOrderDto>> ListPurchaseOrdersAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<PurchaseOrderDto> ExportPurchaseOrdersAsync(string tenantKey, StatusListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<QualityInspectionDto>> ListQualityInspectionsAsync(string tenantKey, QualityInspectionListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    IAsyncEnumerable<QualityInspectionDto> ExportQualityInspectionsAsync(string tenantKey, QualityInspectionListFilter filter, int maxRows, CancellationToken cancellationToken);

    Task<PagedResult<SupplierDto>> ListSuppliersAsync(string tenantKey, ActiveListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<SupplierRfqDto>> ListSupplierRfqsAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<RecipeDto>> ListRecipesAsync(string tenantKey, RecipeListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<ProductSpecificationDto>> ListProductSpecificationsAsync(string tenantKey, ProductSpecificationListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<QualitySampleDto>> ListQualitySamplesAsync(string tenantKey, QualitySampleListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<MaintenanceWorkOrderDto>> ListMaintenanceWorkOrdersAsync(string tenantKey, MaintenanceWorkOrderListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<MachineDto>> ListMachinesAsync(string tenantKey, StatusListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<MaterialDto>> ListMaterialsAsync(string tenantKey, MaterialListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<ProductDto>> ListProductsAsync(string tenantKey, ActiveListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<InventoryTransactionDto>> ListInventoryTransactionsAsync(string tenantKey, InventoryTransactionListFilter filter, ManufacturingListQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Normalized paging request. <paramref name="Paged"/> is true when the caller sent <c>page</c>:
/// the result then carries the real total. Otherwise <paramref name="PageSize"/> is the legacy
/// <c>limit</c> and only that many rows are read (no count). <paramref name="Search"/> is the
/// trimmed <c>q</c> text, or null.
/// </summary>
public sealed record ManufacturingListQuery(bool Paged, int Page, int PageSize, string? Search);

public sealed record LotListFilter(string? Sku, string? Disposition);
public sealed record StatusListFilter(string? Status);
public sealed record ActiveListFilter(bool? Active);
public sealed record DeviationListFilter(Guid? ProductionBatchId, string? Status);
public sealed record RecipeListFilter(string? ProductSku, bool? Active);
public sealed record ProductSpecificationListFilter(string? ProductSku, string? Status);
public sealed record QualityInspectionListFilter(Guid? LotId, string? Status);
public sealed record QualitySampleListFilter(Guid? InspectionId, string? Disposition);
public sealed record MaintenanceWorkOrderListFilter(Guid? MachineId, string? Status);
public sealed record MaterialListFilter(string? MaterialType, bool? Active);
public sealed record InventoryTransactionListFilter(Guid? LotId, string? TransactionType);
