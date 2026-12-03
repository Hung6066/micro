using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.SharedKernel.Authorization;
using static ManufacturingCsv;
using C = ManufacturingListHttp;
using P = His.Hope.SharedKernel.Authorization.HisHopePermissions.Manufacturing;

/// <summary>
/// Plan 2.4: CSV export of the main operator lists, <c>GET /{list}.csv</c> with the same filters
/// as the list. Reading the lists needs no permission, but taking data out does: each export
/// requires the permission of the people who work that area (QC, deviations and CAPAs:
/// quality.inspect; lots: inventory.manage or quality.inspect; purchase orders:
/// procurement.manage; production: production.execute). Every export is written to the audit trail.
/// </summary>
internal static class ExportEndpoints
{
    public static RouteGroupBuilder MapExportEndpoints(this RouteGroupBuilder api)
    {
        var inspect = AuthorizationPolicyNames.Permission(P.QualityInspect);
        var procurement = AuthorizationPolicyNames.Permission(P.ProcurementManage);
        var production = AuthorizationPolicyNames.Permission(P.ProductionExecute);
        var count = new ManufacturingListQuery(true, 1, 1, null);

        api.MapGet("/lots.csv", (string? sku, string? disposition, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new LotListFilter(sku, disposition);
            return C.ExportCsvAsync(context, audit, "lots", "Danh sách lô (Lots)", C.Filters(("sku", sku), ("disposition", disposition)), LotColumns,
                async (tenant, ct) => (await store.ListLotsAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportLotsAsync(tenant, filter, max, ct));
        }).RequireAnyPermission(P.InventoryManage, P.QualityInspect);

        api.MapGet("/production-orders.csv", (string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new StatusListFilter(status);
            return C.ExportCsvAsync(context, audit, "production-orders", "Lệnh sản xuất (Production orders)", C.Filters(("status", status)), ProductionOrderColumns,
                async (tenant, ct) => (await store.ListProductionOrdersAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportProductionOrdersAsync(tenant, filter, max, ct));
        }).RequireAuthorization(production);

        api.MapGet("/production-batches.csv", (string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new StatusListFilter(status);
            return C.ExportCsvAsync(context, audit, "production-batches", "Mẻ sản xuất (Production batches)", C.Filters(("status", status)), ProductionBatchColumns,
                async (tenant, ct) => (await store.ListProductionBatchesAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportProductionBatchesAsync(tenant, filter, max, ct));
        }).RequireAuthorization(production);

        api.MapGet("/quality-inspections.csv", (Guid? lotId, string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new QualityInspectionListFilter(lotId, status);
            return C.ExportCsvAsync(context, audit, "quality-inspections", "Kiểm tra chất lượng (Quality inspections)", C.Filters(("lotId", lotId), ("status", status)), QualityInspectionColumns,
                async (tenant, ct) => (await store.ListQualityInspectionsAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportQualityInspectionsAsync(tenant, filter, max, ct));
        }).RequireAuthorization(inspect);

        api.MapGet("/deviations.csv", (Guid? productionBatchId, string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new DeviationListFilter(productionBatchId, status);
            return C.ExportCsvAsync(context, audit, "deviations", "Sai lệch (Deviations)", C.Filters(("productionBatchId", productionBatchId), ("status", status)), DeviationColumns,
                async (tenant, ct) => (await store.ListDeviationsAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportDeviationsAsync(tenant, filter, max, ct));
        }).RequireAuthorization(inspect);

        api.MapGet("/capas.csv", (string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new StatusListFilter(status);
            return C.ExportCsvAsync(context, audit, "capas", "CAPA", C.Filters(("status", status)), CapaColumns,
                async (tenant, ct) => (await store.ListCapasAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportCapasAsync(tenant, filter, max, ct));
        }).RequireAuthorization(inspect);

        api.MapGet("/purchase-orders.csv", (string? status, HttpContext context, IManufacturingListStore store, IManufacturingAuditTrailStore audit) =>
        {
            var filter = new StatusListFilter(status);
            return C.ExportCsvAsync(context, audit, "purchase-orders", "Đơn mua hàng (Purchase orders)", C.Filters(("status", status)), PurchaseOrderColumns,
                async (tenant, ct) => (await store.ListPurchaseOrdersAsync(tenant, filter, count, ct)).TotalCount,
                (tenant, max, ct) => store.ExportPurchaseOrdersAsync(tenant, filter, max, ct));
        }).RequireAuthorization(procurement);

        return api;
    }

    private static readonly C.Column<LotDto>[] LotColumns =
    [
        new("Mã lô (Lot)", x => x.LotCode),
        new("SKU", x => x.Sku),
        new("Loại lô (Lot type)", x => x.LotType),
        new("Số lượng (Quantity)", x => Number(x.Quantity)),
        new("ĐVT (UOM)", x => x.Uom),
        new("Tình trạng (Disposition)", x => x.Disposition),
        new("Chất lượng (Quality status)", x => x.QualityStatus),
        new("Hạn dùng (Best before)", x => Date(x.BestBefore)),
        new("Ngày sản xuất (Manufactured on)", x => Date(x.ManufacturedOn)),
        new("Ngày nhận UTC (Received at)", x => Time(x.ReceivedAt)),
        new("Cơ sở (Facility)", x => x.FacilityCode),
        new("Vị trí kho (Storage location)", x => x.StorageLocationCode),
        new("Xuất xứ (Origin)", x => x.OriginCountryCode),
        new("CoA", x => x.CertificateOfAnalysisReference),
        new("Lô nguồn (Source lot)", x => x.SourceLotCode),
        new("Người tạo (Created by)", x => x.CreatedBy),
        new("Tạo lúc UTC (Created at)", x => Time(x.CreatedAt)),
    ];

    private static readonly C.Column<ProductionOrderDto>[] ProductionOrderColumns =
    [
        new("Lệnh sản xuất (Order)", x => x.OrderNumber),
        new("SKU sản phẩm (Product SKU)", x => x.ProductSku),
        new("Phiên bản công thức (Recipe version)", x => Count(x.RecipeVersion)),
        new("SL mục tiêu (Target qty)", x => Number(x.TargetQuantity)),
        new("ĐVT (UOM)", x => x.OutputUom),
        new("Trạng thái (Status)", x => x.Status),
        new("Tạo lúc UTC (Created at)", x => Time(x.CreatedAt)),
        new("Phát hành UTC (Released at)", x => Time(x.ReleasedAt)),
    ];

    private static readonly C.Column<ProductionBatchDto>[] ProductionBatchColumns =
    [
        new("Mẻ (Batch)", x => x.BatchNumber),
        new("Trạng thái (Status)", x => x.Status),
        new("Mã lệnh SX (Production order ID)", x => x.ProductionOrderId.ToString()),
        new("SL kế hoạch (Planned qty)", x => Number(x.PlannedQuantity)),
        new("SL thực tế (Actual output)", x => Number(x.ActualOutputQuantity)),
        new("Máy (Machine ID)", x => x.MachineId?.ToString()),
        new("Lô đầu ra (Output lot ID)", x => x.OutputLotId?.ToString()),
        new("Số công đoạn (Operations)", x => Count(x.Operations.Count)),
        new("Tạo lúc UTC (Created at)", x => Time(x.CreatedAt)),
        new("Bắt đầu UTC (Started)", x => Time(x.StartedAt)),
        new("Hoàn thành UTC (Completed)", x => Time(x.CompletedAt)),
    ];

    private static readonly C.Column<QualityInspectionDto>[] QualityInspectionColumns =
    [
        new("Mã kiểm tra (Inspection ID)", x => x.Id.ToString()),
        new("Mã lô hệ thống (Lot ID)", x => x.LotId.ToString()),
        new("Kết quả (Status)", x => x.Status),
        new("Độ ẩm % (Moisture %)", x => Number(x.MoisturePercent)),
        new("Người kiểm (Inspector)", x => x.Inspector),
        new("Tiêu chuẩn (Specification)", x => x.SpecificationReference),
        new("Số chỉ tiêu (Tests)", x => Count(x.Results?.Count ?? 0)),
        new("Chỉ tiêu không đạt (Failed tests)", x => string.Join("; ", (x.Results ?? []).Where(r => !string.Equals(r.Result, "Pass", StringComparison.OrdinalIgnoreCase)).Select(r => r.TestCode))),
        new("Ghi chú (Notes)", x => x.Notes),
        new("Kiểm lúc UTC (Inspected at)", x => Time(x.InspectedAt)),
    ];

    private static readonly C.Column<ManufacturingDeviationDto>[] DeviationColumns =
    [
        new("Mã sai lệch (Deviation ID)", x => x.Id.ToString()),
        new("Mẻ (Batch ID)", x => x.ProductionBatchId.ToString()),
        new("Loại (Type)", x => x.Type),
        new("Mô tả (Description)", x => x.Description),
        new("Ảnh hưởng (Impact)", x => x.Impact),
        new("Trạng thái (Status)", x => x.Status),
        new("Người đề nghị (Requested by)", x => x.RequestedBy),
        new("Người duyệt (Approved by)", x => x.ApprovedBy),
        new("Kết luận (Resolution)", x => x.ResolutionNotes),
        new("Tạo lúc UTC (Created at)", x => Time(x.CreatedAt)),
        new("Duyệt lúc UTC (Approved at)", x => Time(x.ApprovedAt)),
        new("Đóng lúc UTC (Closed at)", x => Time(x.ClosedAt)),
    ];

    private static readonly C.Column<CapaDto>[] CapaColumns =
    [
        new("Mã CAPA (CAPA ID)", x => x.Id.ToString()),
        new("Tiêu đề (Title)", x => x.Title),
        new("Vấn đề (Problem)", x => x.ProblemDescription),
        new("Nguyên nhân gốc (Root cause)", x => x.RootCause),
        new("Hành động khắc phục (Corrective action)", x => x.CorrectiveAction),
        new("Hành động phòng ngừa (Preventive action)", x => x.PreventiveAction),
        new("Người phụ trách (Owner)", x => x.Owner),
        new("Trạng thái (Status)", x => x.Status),
        new("Sai lệch (Deviation ID)", x => x.DeviationId?.ToString()),
        new("Nhà cung cấp (Supplier ID)", x => x.SupplierId?.ToString()),
        new("Hạn UTC (Due at)", x => Time(x.DueAt)),
        new("Tạo lúc UTC (Created at)", x => Time(x.CreatedAt)),
        new("Đóng lúc UTC (Closed at)", x => Time(x.ClosedAt)),
    ];

    private static readonly C.Column<PurchaseOrderDto>[] PurchaseOrderColumns =
    [
        new("Đơn mua hàng (Purchase order)", x => x.OrderNumber),
        new("Mã NCC (Supplier code)", x => x.SupplierCode),
        new("Nhà cung cấp (Supplier)", x => x.SupplierName),
        new("Trạng thái (Status)", x => x.Status),
        new("Tiền tệ (Currency)", x => x.Currency),
        new("Số dòng (Lines)", x => Count(x.Lines.Count)),
        new("SL đặt (Ordered qty)", x => Number(x.Lines.Sum(l => l.OrderedQuantity))),
        new("SL đã nhận (Received qty)", x => Number(x.Lines.Sum(l => l.ReceivedQuantity))),
        new("Giá trị (Amount)", x => Number(x.Lines.Sum(l => l.OrderedQuantity * l.UnitPrice))),
        new("Ngày đặt UTC (Ordered at)", x => Time(x.OrderedAt)),
        new("Ngày dự kiến UTC (Expected at)", x => Time(x.ExpectedAt)),
    ];
}
