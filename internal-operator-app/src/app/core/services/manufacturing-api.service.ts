import { HttpClient, HttpParams } from "@angular/common/http";
import { Injectable, inject } from "@angular/core";
import { Observable, catchError, map, of, throwError } from "rxjs";
import {
  HisHopeLotDto,
  HisHopeLotReservationDto,
  HisHopeGenealogyDto,
  HisHopeRecallImpactDto,
  HisHopeEpcisDocumentDto,
  HisHopeFefoLotDto,
  HisHopeInventoryTransactionDto,
  HisHopeEventReceiptDto,
  HisHopeCostProjectionDto,
  HisHopeManufacturingDashboardSummaryDto,
  HisHopeManufacturingProductionKpiDto,
  HisHopeManufacturingMachineHealthDto,
  HisHopeManufacturingOeeDto,
  HisHopeManufacturingMachineDto,
  HisHopeMachineTelemetryDto,
  HisHopeInboundReceiptDto,
  HisHopeManufacturingProductionCostDto,
  HisHopeManufacturingExecutiveExceptionDto,
  HisHopeManufacturingMaterialRequirementDto,
  HisHopeQualityInspectionDto,
  HisHopeQualitySampleDto,
  HisHopeInspectionPlanVersionDto,
  HisHopeSalesForecastDto,
  HisHopeSalesForecastMaterialRequirementDto,
  HisHopeManufacturingSalesAllocationDto,
  HisHopeManufacturingAvailabilityDto,
  HisHopeManufacturingDowntimeDto,
  HisHopeMaintenanceWorkOrderDto,
  HisHopeMaintenancePlanDto,
  HisHopeMachineCalibrationDto,
  HisHopeRecipeDto,
  HisHopeCreateRecipeRequest,
  HisHopeProductSpecificationDto,
  HisHopeManufacturingDeviationDto,
  HisHopeProductionBatchDto,
  HisHopeProductionOrderDto,
  HisHopeOperationExecutionDto,
  HisHopeLossReviewDto,
  HisHopePurchaseOrderDto,
  HisHopeSupplierDto,
  HisHopeSupplierCertificateDto,
  HisHopeSupplierMaterialApprovalDto,
  HisHopeSupplierRfqDto,
  HisHopeSupplierQuotationDto,
  HisHopeUomConversionDto,
  HisHopeCapaDto,
  HisHopeSupplierEvaluationDto,
  HisHopeProductionBatchCostDto,
  HisHopeEntityStatusHistoryDto,
  HisHopeCrossEntityWorkflowTraceDto,
  HisHopeManufacturingWorkflowDefinitionDto,
  HisHopeOperationMeasurementDto,
  HisHopeSalesActualDto,
  HisHopeMlFeatureSnapshotDto,
  HisHopeMlDatasetQualityDto,
} from "@his-hope/frontend-foundation/contracts";
import { environment } from "../../../environments/environment";
import { Gs1GtinSuggestionDto, Gs1SettingsDto, OperatorFacilityDto, OperatorMaterialDto, OperatorProductDto, OperatorStorageLocationDto, OperatorSupplierDto, OperatorUomDto, OperatorWarehouseDto, ReferenceCodeDto } from "../contracts/manufacturing-codes";
import { RowVersionSource, ifMatch } from "../http/row-version";
import { ManufacturingPage, ManufacturingPageRequest, toManufacturingPage } from "../utils/server-paged-list";

/** Extra filters of a paged list, sent next to page/pageSize/q; empty values are left out. */
type ListFilters = Record<string, string | number | boolean | null | undefined>;

function manufacturingBaseUrl(): string | null {
  return "manufacturingApiUrl" in environment
    ? (environment.manufacturingApiUrl as string | undefined) ?? null
    : null;
}

@Injectable({ providedIn: "root" })
export class ManufacturingApiService {
  private readonly http = inject(HttpClient);

  isEnabled(): boolean {
    return !!manufacturingBaseUrl();
  }

  getDashboardSummary(): Observable<HisHopeManufacturingDashboardSummaryDto> {
    return this.http.get<HisHopeManufacturingDashboardSummaryDto>(
      `${this.base()}/dashboard/manufacturing-summary`,
    );
  }

  getProductionKpis(): Observable<HisHopeManufacturingProductionKpiDto> {
    return this.http.get<HisHopeManufacturingProductionKpiDto>(
      `${this.base()}/dashboard/production-kpis`,
    );
  }

  getMachineHealth(): Observable<HisHopeManufacturingMachineHealthDto> {
    return this.http.get<HisHopeManufacturingMachineHealthDto>(
      `${this.base()}/dashboard/machine-health`,
    );
  }

  getOee(machineId?: string): Observable<HisHopeManufacturingOeeDto> {
    let params = new HttpParams();
    if (machineId) params = params.set("machineId", machineId);
    return this.http.get<HisHopeManufacturingOeeDto>(`${this.base()}/dashboard/oee`, { params });
  }

  getMachines(status?: string): Observable<HisHopeManufacturingMachineDto[]> {
    let params = new HttpParams();
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeManufacturingMachineDto[]>(`${this.base()}/machines`, { params });
  }

  getProductionCosts(): Observable<HisHopeManufacturingProductionCostDto> {
    return this.http.get<HisHopeManufacturingProductionCostDto>(
      `${this.base()}/dashboard/production-costs`,
    );
  }

  getCostProjection(productSku: string, plannedQuantity: number, recipeVersion?: number): Observable<HisHopeCostProjectionDto> {
    let params = new HttpParams().set("productSku", productSku).set("plannedQuantity", String(plannedQuantity));
    if (recipeVersion !== undefined) params = params.set("recipeVersion", String(recipeVersion));
    return this.http.get<HisHopeCostProjectionDto>(`${this.base()}/dashboard/cost-projection`, { params });
  }

  getExecutiveExceptions(): Observable<HisHopeManufacturingExecutiveExceptionDto[]> {
    return this.http.get<HisHopeManufacturingExecutiveExceptionDto[]>(`${this.base()}/dashboard/exceptions`);
  }

  getMaterialRequirements(productionOrderId?: string): Observable<HisHopeManufacturingMaterialRequirementDto[]> {
    let params = new HttpParams();
    if (productionOrderId) params = params.set("productionOrderId", productionOrderId);
    return this.http.get<HisHopeManufacturingMaterialRequirementDto[]>(`${this.base()}/planning/material-requirements`, { params });
  }

  getSalesForecasts(productSku?: string): Observable<HisHopeSalesForecastDto[]> {
    let params = new HttpParams();
    if (productSku) params = params.set("productSku", productSku);
    return this.http.get<HisHopeSalesForecastDto[]>(`${this.base()}/sales/forecasts`, { params });
  }

  createSalesForecast(request: { productSku: string; periodStart: string; periodEnd: string; quantity: number; uom: string; source?: string; actor?: string; version?: number }): Observable<HisHopeSalesForecastDto> {
    return this.http.post<HisHopeSalesForecastDto>(`${this.base()}/sales/forecasts`, request);
  }

  getOperationMeasurements(batchId: string, limit = 500): Observable<HisHopeOperationMeasurementDto[]> {
    return this.http.get<HisHopeOperationMeasurementDto[]>(`${this.base()}/production-batches/${batchId}/measurements`, { params: { limit } });
  }

  recordOperationMeasurement(batchId: string, request: { productionBatchId: string; measurementType: string; value: number; uom: string; measuredAt: string; operationExecutionId?: string; machineId?: string; lotId?: string; source?: string; sequence?: number; notes?: string }): Observable<HisHopeOperationMeasurementDto> {
    return this.http.post<HisHopeOperationMeasurementDto>(`${this.base()}/production-batches/${batchId}/measurements`, request);
  }

  getSalesActuals(productSku?: string, limit = 500): Observable<HisHopeSalesActualDto[]> {
    let params = new HttpParams().set("limit", String(limit));
    if (productSku) params = params.set("productSku", productSku);
    return this.http.get<HisHopeSalesActualDto[]>(`${this.base()}/sales/actuals`, { params });
  }

  recordSalesActual(request: { productSku: string; periodStart: string; periodEnd: string; quantity: number; uom: string; channel?: string; region?: string; source?: string; actor?: string }): Observable<HisHopeSalesActualDto> {
    return this.http.post<HisHopeSalesActualDto>(`${this.base()}/sales/actuals`, request);
  }

  getMlFeatureSnapshots(datasetKey: string, options?: { from?: string; to?: string; limit?: number }): Observable<HisHopeMlFeatureSnapshotDto[]> {
    let params = new HttpParams();
    if (options?.from) params = params.set("from", options.from);
    if (options?.to) params = params.set("to", options.to);
    if (options?.limit) params = params.set("limit", String(options.limit));
    return this.http.get<HisHopeMlFeatureSnapshotDto[]>(`${this.base()}/ml/datasets/${encodeURIComponent(datasetKey)}/snapshots`, { params });
  }

  createMlFeatureSnapshot(datasetKey: string, request: { datasetKey: string; entityType: string; entityId: string; asOf: string; featuresJson: string; labelJson?: string; sourceEventIdsJson?: string; split?: string; schemaVersion?: number }): Observable<HisHopeMlFeatureSnapshotDto> {
    return this.http.post<HisHopeMlFeatureSnapshotDto>(`${this.base()}/ml/datasets/${encodeURIComponent(datasetKey)}/snapshots`, request);
  }

  getMlDatasetQuality(datasetKey: string): Observable<HisHopeMlDatasetQualityDto> {
    return this.http.get<HisHopeMlDatasetQualityDto>(`${this.base()}/ml/datasets/${encodeURIComponent(datasetKey)}/quality`);
  }

  getSalesForecastMaterialRequirements(forecastId: string): Observable<HisHopeSalesForecastMaterialRequirementDto[]> {
    return this.http.get<HisHopeSalesForecastMaterialRequirementDto[]>(`${this.base()}/planning/forecast-material-requirements/${forecastId}`);
  }

  allocateSales(sku: string, request: { salesOrderId: string; quantity: number; facilityId?: string; expiresAt?: string }): Observable<HisHopeManufacturingSalesAllocationDto> {
    return this.http.post<HisHopeManufacturingSalesAllocationDto>(`${this.base()}/sales/allocations/${encodeURIComponent(sku)}`, request);
  }

  getSalesAllocations(options?: { sku?: string; salesOrderId?: string; limit?: number }): Observable<HisHopeManufacturingSalesAllocationDto[]> {
    let params = new HttpParams().set("limit", String(options?.limit ?? 100));
    if (options?.sku) params = params.set("sku", options.sku);
    if (options?.salesOrderId) params = params.set("salesOrderId", options.salesOrderId);
    return this.http.get<HisHopeManufacturingSalesAllocationDto[]>(`${this.base()}/sales/allocations`, { params });
  }

  getAvailability(sku: string): Observable<HisHopeManufacturingAvailabilityDto> {
    return this.http.get<HisHopeManufacturingAvailabilityDto>(
      `${this.base()}/products/${encodeURIComponent(sku)}/availability`,
    );
  }

  getFefoLots(sku: string, limit = 50): Observable<HisHopeFefoLotDto[]> {
    return this.http.get<HisHopeFefoLotDto[]>(`${this.base()}/products/${encodeURIComponent(sku)}/fefo`, { params: { limit } });
  }

  releaseReservation(reservationId: string): Observable<HisHopeLotReservationDto> {
    return this.http.post<HisHopeLotReservationDto>(`${this.base()}/reservations/${reservationId}/release`, {});
  }

  getInventoryTransactions(lotId: string, limit = 50): Observable<HisHopeInventoryTransactionDto[]> {
    return this.http.get<HisHopeInventoryTransactionDto[]>(`${this.base()}/lots/${lotId}/inventory-transactions`, { params: { limit } });
  }

  getEventReceipts(eventType?: string, limit = 50): Observable<HisHopeEventReceiptDto[]> {
    let params = new HttpParams().set("limit", String(limit));
    if (eventType) params = params.set("eventType", eventType);
    return this.http.get<HisHopeEventReceiptDto[]>(`${this.base()}/events/receipts`, { params });
  }

  getMachineDowntimes(machineId?: string, status?: string): Observable<HisHopeManufacturingDowntimeDto[]> {
    let params = new HttpParams();
    if (machineId) params = params.set("machineId", machineId);
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeManufacturingDowntimeDto[]>(`${this.base()}/machine-downtimes`, { params });
  }

  getRecipes(productSku?: string, active?: boolean): Observable<HisHopeRecipeDto[]> {
    let params = new HttpParams();
    if (productSku) params = params.set("productSku", productSku);
    if (active !== undefined) params = params.set("active", String(active));
    return this.http.get<HisHopeRecipeDto[]>(`${this.base()}/recipes`, { params });
  }

  createRecipe(request: Omit<HisHopeCreateRecipeRequest, "tenantKey">): Observable<HisHopeRecipeDto> {
    return this.http.post<HisHopeRecipeDto>(`${this.base()}/recipes`, request);
  }

  submitRecipe(recipeId: string, actor: string, version?: RowVersionSource): Observable<HisHopeRecipeDto> {
    return this.http.post<HisHopeRecipeDto>(`${this.base()}/recipes/${recipeId}/submit`, { actor }, { context: ifMatch(version) });
  }

  approveRecipe(recipeId: string, actor: string, effectiveFrom?: string, effectiveTo?: string, version?: RowVersionSource): Observable<HisHopeRecipeDto> {
    return this.http.post<HisHopeRecipeDto>(`${this.base()}/recipes/${recipeId}/approve`, { actor, effectiveFrom, effectiveTo }, { context: ifMatch(version) });
  }

  retireRecipe(recipeId: string, actor: string, version?: RowVersionSource): Observable<HisHopeRecipeDto> {
    return this.http.post<HisHopeRecipeDto>(`${this.base()}/recipes/${recipeId}/retire`, { actor }, { context: ifMatch(version) });
  }

  getProductSpecifications(productSku?: string, status?: string): Observable<HisHopeProductSpecificationDto[]> {
    let params = new HttpParams();
    if (productSku) params = params.set("productSku", productSku);
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeProductSpecificationDto[]>(`${this.base()}/product-specifications`, { params });
  }

  createProductSpecification(request: { productSku: string; targetMoisturePercent: number; packaging: string; shelfLifeDays: number; qcSpec: string }): Observable<HisHopeProductSpecificationDto> {
    return this.http.post<HisHopeProductSpecificationDto>(`${this.base()}/product-specifications`, request);
  }

  approveProductSpecification(specificationId: string, actor: string, version?: RowVersionSource): Observable<HisHopeProductSpecificationDto> {
    return this.http.post<HisHopeProductSpecificationDto>(`${this.base()}/product-specifications/${specificationId}/approve`, { actor }, { context: ifMatch(version) });
  }

  retireProductSpecification(specificationId: string, actor: string, version?: RowVersionSource): Observable<HisHopeProductSpecificationDto> {
    return this.http.post<HisHopeProductSpecificationDto>(`${this.base()}/product-specifications/${specificationId}/retire`, { actor }, { context: ifMatch(version) });
  }

  getDeviations(options?: { productionBatchId?: string; status?: string }): Observable<HisHopeManufacturingDeviationDto[]> {
    let params = new HttpParams();
    if (options?.productionBatchId) params = params.set("productionBatchId", options.productionBatchId);
    if (options?.status) params = params.set("status", options.status);
    return this.http.get<HisHopeManufacturingDeviationDto[]>(`${this.base()}/deviations`, { params });
  }

  createDeviation(batchId: string, request: { type: string; description: string; impact: string; requestedBy: string }): Observable<HisHopeManufacturingDeviationDto> {
    return this.http.post<HisHopeManufacturingDeviationDto>(`${this.base()}/production-batches/${batchId}/deviations`, request);
  }

  approveDeviation(deviationId: string, actor: string, notes?: string, version?: RowVersionSource): Observable<HisHopeManufacturingDeviationDto> {
    return this.http.post<HisHopeManufacturingDeviationDto>(`${this.base()}/deviations/${deviationId}/approve`, { actor, notes }, { context: ifMatch(version) });
  }

  rejectDeviation(deviationId: string, actor: string, notes?: string, version?: RowVersionSource): Observable<HisHopeManufacturingDeviationDto> {
    return this.http.post<HisHopeManufacturingDeviationDto>(`${this.base()}/deviations/${deviationId}/reject`, { actor, notes }, { context: ifMatch(version) });
  }

  closeDeviation(deviationId: string, actor: string, notes?: string, version?: RowVersionSource): Observable<HisHopeManufacturingDeviationDto> {
    return this.http.post<HisHopeManufacturingDeviationDto>(`${this.base()}/deviations/${deviationId}/close`, { actor, notes }, { context: ifMatch(version) });
  }

  getManufacturingWorkflow(entityType: string): Observable<HisHopeManufacturingWorkflowDefinitionDto> {
    return this.http.get<HisHopeManufacturingWorkflowDefinitionDto>(`${this.base()}/workflows/${entityType}`);
  }

  getBatchStatusHistory(batchId: string): Observable<HisHopeEntityStatusHistoryDto[]> {
    return this.http.get<HisHopeEntityStatusHistoryDto[]>(`${this.base()}/production-batches/${batchId}/status-history`);
  }

  getPurchaseOrderStatusHistory(purchaseOrderId: string): Observable<HisHopeEntityStatusHistoryDto[]> {
    return this.http.get<HisHopeEntityStatusHistoryDto[]>(`${this.base()}/purchase-orders/${purchaseOrderId}/status-history`);
  }

  getDeviationStatusHistory(deviationId: string): Observable<HisHopeEntityStatusHistoryDto[]> {
    return this.http.get<HisHopeEntityStatusHistoryDto[]>(`${this.base()}/deviations/${deviationId}/status-history`);
  }

  getCrossEntityWorkflow(entityType: string, entityId: string): Observable<HisHopeCrossEntityWorkflowTraceDto> {
    return this.http.get<HisHopeCrossEntityWorkflowTraceDto>(
      `${this.base()}/entities/${encodeURIComponent(entityType)}/${entityId}/cross-workflow`,
    );
  }

  openMachineDowntime(machineId: string, request: { reason: string; startedAt: string; productionBatchId?: string; operationExecutionId?: string; notes?: string }): Observable<HisHopeManufacturingDowntimeDto> {
    return this.http.post<HisHopeManufacturingDowntimeDto>(`${this.base()}/machines/${machineId}/downtimes`, request);
  }

  resolveMachineDowntime(machineId: string, downtimeId: string, request: { endedAt: string; notes?: string }): Observable<HisHopeManufacturingDowntimeDto> {
    return this.http.post<HisHopeManufacturingDowntimeDto>(`${this.base()}/machines/${machineId}/downtimes/${downtimeId}/resolve`, request);
  }

  getMaintenanceWorkOrders(machineId?: string, status?: string): Observable<HisHopeMaintenanceWorkOrderDto[]> {
    let params = new HttpParams();
    if (machineId) params = params.set("machineId", machineId);
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeMaintenanceWorkOrderDto[]>(`${this.base()}/maintenance-work-orders`, { params });
  }

  generateDueMaintenanceWorkOrders(): Observable<HisHopeMaintenanceWorkOrderDto[]> {
    return this.http.post<HisHopeMaintenanceWorkOrderDto[]>(`${this.base()}/maintenance-work-orders/generate`, {});
  }

  getMachineTelemetry(machineId: string, limit = 50): Observable<HisHopeMachineTelemetryDto[]> {
    return this.http.get<HisHopeMachineTelemetryDto[]>(`${this.base()}/machines/${machineId}/telemetry`, { params: { limit } });
  }

  recordMachineTelemetry(machineId: string, request: { eventId: string; observedAt: string; source: string; state?: string; meterName?: string; meterValue?: number; sequence?: number }): Observable<HisHopeMachineTelemetryDto> {
    return this.http.post<HisHopeMachineTelemetryDto>(`${this.base()}/machines/${machineId}/telemetry`, request);
  }

  createMaintenanceWorkOrder(machineId: string, request: { dueAt: string; maintenanceType?: string; assignedTo?: string; notes?: string }): Observable<HisHopeMaintenanceWorkOrderDto> {
    return this.http.post<HisHopeMaintenanceWorkOrderDto>(`${this.base()}/machines/${machineId}/maintenance-work-orders`, request);
  }

  completeMaintenanceWorkOrder(machineId: string, workOrderId: string, request: { technician: string; completedAt: string; nextMaintenanceAt?: string; evidence?: string }, version?: RowVersionSource): Observable<HisHopeMaintenanceWorkOrderDto> {
    return this.http.post<HisHopeMaintenanceWorkOrderDto>(`${this.base()}/machines/${machineId}/maintenance-work-orders/${workOrderId}/complete`, request, { context: ifMatch(version) });
  }

  getMaintenancePlans(machineId?: string, active?: boolean, limit = 100): Observable<HisHopeMaintenancePlanDto[]> {
    let params = new HttpParams().set("limit", String(limit));
    if (machineId) params = params.set("machineId", machineId);
    if (active !== undefined) params = params.set("active", String(active));
    return this.http.get<HisHopeMaintenancePlanDto[]>(`${this.base()}/maintenance-plans`, { params });
  }

  createMaintenancePlan(machineId: string, request: { planCode: string; maintenanceType: string; frequencyDays: number; nextDueAt: string; checklist?: string; assignedTo?: string; active?: boolean; createdBy?: string }): Observable<HisHopeMaintenancePlanDto> {
    return this.http.post<HisHopeMaintenancePlanDto>(`${this.base()}/machines/${machineId}/maintenance-plans`, request);
  }

  getMachineCalibrations(machineId: string, limit = 100): Observable<HisHopeMachineCalibrationDto[]> {
    return this.http.get<HisHopeMachineCalibrationDto[]>(`${this.base()}/machines/${machineId}/calibrations`, { params: { limit } });
  }

  createMachineCalibration(machineId: string, request: { calibrationType: string; certificateNumber: string; calibratedAt: string; nextDueAt: string; result?: string; provider?: string; evidenceReference?: string; notes?: string; createdBy?: string }): Observable<HisHopeMachineCalibrationDto> {
    return this.http.post<HisHopeMachineCalibrationDto>(`${this.base()}/machines/${machineId}/calibrations`, request);
  }

  getLots(options?: {
    sku?: string;
    disposition?: string;
    limit?: number;
  }): Observable<HisHopeLotDto[]> {
    let params = new HttpParams();
    if (options?.sku) params = params.set("sku", options.sku);
    if (options?.disposition) params = params.set("disposition", options.disposition);
    if (options?.limit) params = params.set("limit", String(options.limit));
    return this.http.get<HisHopeLotDto[]>(`${this.base()}/lots`, { params });
  }

  /** Server-side page of lots (plan 2.5): page/pageSize/q plus the usual filters. */
  getLotsPage(query: { page: number; pageSize: number; q?: string; disposition?: string }): Observable<ManufacturingPage<HisHopeLotDto>> {
    const { disposition, ...request } = query;
    return this.getPage<HisHopeLotDto>("lots", request, { disposition });
  }

  reserveLot(lotId: string, request: { referenceType: string; referenceId: string; quantity: number; facilityId?: string }): Observable<HisHopeLotReservationDto> {
    return this.http.post<HisHopeLotReservationDto>(`${this.base()}/lots/${lotId}/reservations`, request);
  }

  getLotReservations(lotId: string, status?: string, limit = 100): Observable<HisHopeLotReservationDto[]> {
    let params = new HttpParams().set("limit", String(limit));
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeLotReservationDto[]>(`${this.base()}/lots/${lotId}/reservations`, { params });
  }

  getProductionOrders(status?: string): Observable<HisHopeProductionOrderDto[]> {
    let params = new HttpParams();
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeProductionOrderDto[]>(
      `${this.base()}/production-orders`,
      { params },
    );
  }

  getProductionBatches(status?: string): Observable<HisHopeProductionBatchDto[]> {
    let params = new HttpParams();
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeProductionBatchDto[]>(
      `${this.base()}/production-batches`,
      { params },
    );
  }

  releaseProductionOrder(orderId: string, version?: RowVersionSource): Observable<HisHopeProductionOrderDto> {
    return this.http.post<HisHopeProductionOrderDto>(
      `${this.base()}/production-orders/${orderId}/release`,
      {},
      { context: ifMatch(version) },
    );
  }

  startProductionBatch(batchId: string, version?: RowVersionSource): Observable<HisHopeProductionBatchDto> {
    return this.http.post<HisHopeProductionBatchDto>(
      `${this.base()}/production-batches/${batchId}/start`,
      {},
      { context: ifMatch(version) },
    );
  }

  createProductionBatch(request: { productionOrderId: string; batchNumber: string; plannedQuantity?: number; machineId?: string; inputs?: Array<{ lotId: string; reservationId: string; quantity: number }> }): Observable<HisHopeProductionBatchDto> {
    return this.http.post<HisHopeProductionBatchDto>(`${this.base()}/production-batches`, request);
  }

  createProductionOrder(request: { orderNumber: string; productSku: string; recipeId: string; targetQuantity: number; outputUom: string }): Observable<HisHopeProductionOrderDto> {
    return this.http.post<HisHopeProductionOrderDto>(`${this.base()}/production-orders`, request);
  }

  cancelProductionOrder(orderId: string, version?: RowVersionSource): Observable<HisHopeProductionOrderDto> {
    return this.http.post<HisHopeProductionOrderDto>(`${this.base()}/production-orders/${orderId}/cancel`, {}, { context: ifMatch(version) });
  }

  getProductionBatchCost(batchId: string): Observable<HisHopeProductionBatchCostDto | null> {
    return this.http.get<HisHopeProductionBatchCostDto>(`${this.base()}/production-batches/${batchId}/cost`).pipe(
      catchError((error) => error.status === 404 ? of(null) : throwError(() => error)),
    );
  }

  calculateProductionBatchCost(batchId: string, request: { laborCost?: number; overheadCost?: number; currency?: string; actor?: string }): Observable<HisHopeProductionBatchCostDto> {
    return this.http.post<HisHopeProductionBatchCostDto>(`${this.base()}/production-batches/${batchId}/cost`, request);
  }

  pauseProductionBatch(batchId: string, version?: RowVersionSource): Observable<HisHopeProductionBatchDto> {
    return this.http.post<HisHopeProductionBatchDto>(`${this.base()}/production-batches/${batchId}/pause`, {}, { context: ifMatch(version) });
  }

  resumeProductionBatch(batchId: string, version?: RowVersionSource): Observable<HisHopeProductionBatchDto> {
    return this.http.post<HisHopeProductionBatchDto>(`${this.base()}/production-batches/${batchId}/resume`, {}, { context: ifMatch(version) });
  }

  completeProductionBatch(batchId: string, version?: RowVersionSource): Observable<HisHopeProductionBatchDto> {
    return this.http.post<HisHopeProductionBatchDto>(`${this.base()}/production-batches/${batchId}/complete`, {}, { context: ifMatch(version) });
  }

  recordProductionOperation(batchId: string, request: {
    sequence: number;
    processStep: string;
    operator: string;
    inputQuantity: number;
    outputQuantity: number;
    required?: boolean;
    qcStatus?: string;
    startedAt?: string;
  }): Observable<HisHopeOperationExecutionDto> {
    return this.http.post<HisHopeOperationExecutionDto>(`${this.base()}/production-batches/${batchId}/operations`, request);
  }

  changeLotDisposition(lotId: string, disposition: string, expectedUpdatedAt?: string | null, version?: RowVersionSource): Observable<HisHopeLotDto> {
    return this.http.post<HisHopeLotDto>(`${this.base()}/lots/${lotId}/disposition`, { disposition, expectedUpdatedAt }, { context: ifMatch(version) });
  }

  getLotGenealogy(lotId: string, direction: "upstream" | "downstream" = "upstream"): Observable<HisHopeGenealogyDto> {
    return this.http.get<HisHopeGenealogyDto>(`${this.base()}/lots/${lotId}/genealogy`, { params: { direction } });
  }

  getLotQualityInspections(lotId: string, limit = 25): Observable<HisHopeQualityInspectionDto[]> {
    return this.http.get<HisHopeQualityInspectionDto[]>(`${this.base()}/lots/${lotId}/quality-inspections`, { params: { limit } });
  }

  createQualityInspection(request: { lotId: string; status: string; moisturePercent: number; inspector: string; notes?: string; specificationReference?: string; results?: Array<{ testCode: string; testName: string; measuredValue: number; uom: string; result: string; lowerLimit?: number; upperLimit?: number; method?: string; evidenceReference?: string }> }): Observable<HisHopeQualityInspectionDto> {
    return this.http.post<HisHopeQualityInspectionDto>(`${this.base()}/quality-inspections`, request);
  }

  getInspectionPlanVersions(productSku?: string, status?: string, limit = 100): Observable<HisHopeInspectionPlanVersionDto[]> {
    let params = new HttpParams().set("limit", String(limit));
    if (productSku) params = params.set("productSku", productSku);
    if (status) params = params.set("status", status);
    return this.http.get<HisHopeInspectionPlanVersionDto[]>(`${this.base()}/inspection-plan-versions`, { params });
  }

  createInspectionPlanVersion(request: { planCode: string; productSku: string; version: number; samplingMethod: string; samplingFrequency: string; acceptanceCriteria: string; status?: string; effectiveFrom?: string; effectiveTo?: string; createdBy?: string }): Observable<HisHopeInspectionPlanVersionDto> {
    return this.http.post<HisHopeInspectionPlanVersionDto>(`${this.base()}/inspection-plan-versions`, request);
  }

  updateInspectionPlanStatus(planId: string, status: string, actor = "operator"): Observable<HisHopeInspectionPlanVersionDto> {
    return this.http.post<HisHopeInspectionPlanVersionDto>(`${this.base()}/inspection-plan-versions/${planId}/status`, { actor }, { params: { status } });
  }

  getQualitySamples(options?: { inspectionId?: string; disposition?: string; limit?: number }): Observable<HisHopeQualitySampleDto[]> {
    let params = new HttpParams().set("limit", String(options?.limit ?? 100));
    if (options?.inspectionId) params = params.set("inspectionId", options.inspectionId);
    if (options?.disposition) params = params.set("disposition", options.disposition);
    return this.http.get<HisHopeQualitySampleDto[]>(`${this.base()}/quality-samples`, { params });
  }

  createQualitySample(request: { inspectionId: string; sampleCode: string; collectedBy: string; collectedAt?: string; location?: string; notes?: string }): Observable<HisHopeQualitySampleDto> {
    return this.http.post<HisHopeQualitySampleDto>(`${this.base()}/quality-samples`, request);
  }

  updateQualitySampleDisposition(sampleId: string, disposition: string, actor = "operator", reason?: string, version?: RowVersionSource): Observable<HisHopeQualitySampleDto> {
    return this.http.post<HisHopeQualitySampleDto>(`${this.base()}/quality-samples/${sampleId}/disposition`, { disposition, actor, reason }, { context: ifMatch(version) });
  }

  reviewLoss(
    batchId: string,
    operationId: string,
    request: { decision: "Approved" | "Rejected"; reviewer: string; notes?: string },
  ): Observable<HisHopeLossReviewDto> {
    return this.http.post<HisHopeLossReviewDto>(
      `${this.base()}/production-batches/${batchId}/operations/${operationId}/loss-review`,
      request,
    );
  }

  getSuppliers(active?: boolean): Observable<HisHopeSupplierDto[]> {
    let params = new HttpParams();
    if (active !== undefined) params = params.set("active", String(active));
    return this.http.get<HisHopeSupplierDto[]>(`${this.base()}/suppliers`, { params });
  }

  getFacilities(active = true): Observable<OperatorFacilityDto[]> {
    return this.http.get<OperatorFacilityDto[]>(`${this.base()}/facilities`, { params: { active: String(active) } });
  }

  createFacility(request: { code: string; name: string; active?: boolean; gln?: string }): Observable<OperatorFacilityDto> {
    return this.http.post<OperatorFacilityDto>(`${this.base()}/facilities`, request);
  }

  getRecallImpact(lotId: string, maxLots = 500): Observable<HisHopeRecallImpactDto> {
    return this.http.get<HisHopeRecallImpactDto>(`${this.base()}/lots/${lotId}/recall-impact`, { params: { maxLots: String(maxLots) } });
  }

  getEpcisEvents(from?: string, to?: string, limit = 500): Observable<HisHopeEpcisDocumentDto> {
    let params = new HttpParams().set("limit", String(limit));
    if (from) params = params.set("from", from);
    if (to) params = params.set("to", to);
    return this.http.get<HisHopeEpcisDocumentDto>(`${this.base()}/traceability/epcis`, { params });
  }
  // Code fields (gln, gtin, hsCode, uneceCode) on updates: omitted keeps the stored value, "" clears it.
  updateFacility(id: string, request: { code: string; name: string; active: boolean; gln?: string }): Observable<OperatorFacilityDto> { return this.http.patch<OperatorFacilityDto>(`${this.base()}/facilities/${id}`, request); }
  getWarehouses(facilityId?: string, active = true): Observable<OperatorWarehouseDto[]> { let params = new HttpParams().set("active", String(active)); if (facilityId) params = params.set("facilityId", facilityId); return this.http.get<OperatorWarehouseDto[]>(`${this.base()}/warehouses`, { params }); }
  createWarehouse(request: { facilityId: string; code: string; name: string; active?: boolean; gln?: string }): Observable<OperatorWarehouseDto> { return this.http.post<OperatorWarehouseDto>(`${this.base()}/warehouses`, request); }
  updateWarehouse(id: string, request: { facilityId: string; code: string; name: string; active: boolean; gln?: string }): Observable<OperatorWarehouseDto> { return this.http.patch<OperatorWarehouseDto>(`${this.base()}/warehouses/${id}`, request); }
  getStorageLocations(warehouseId?: string, active = true): Observable<OperatorStorageLocationDto[]> { let params = new HttpParams().set("active", String(active)); if (warehouseId) params = params.set("warehouseId", warehouseId); return this.http.get<OperatorStorageLocationDto[]>(`${this.base()}/storage-locations`, { params }); }
  createStorageLocation(request: { warehouseId: string; code: string; name: string; active?: boolean; gln?: string }): Observable<OperatorStorageLocationDto> { return this.http.post<OperatorStorageLocationDto>(`${this.base()}/storage-locations`, request); }
  updateStorageLocation(id: string, request: { warehouseId: string; code: string; name: string; active: boolean; gln?: string }): Observable<OperatorStorageLocationDto> { return this.http.patch<OperatorStorageLocationDto>(`${this.base()}/storage-locations/${id}`, request); }

  getUoms(active = true): Observable<OperatorUomDto[]> { return this.http.get<OperatorUomDto[]>(`${this.base()}/uoms`, { params: { active: String(active) } }); }
  getMaterials(materialType?: string, active = true): Observable<OperatorMaterialDto[]> { let params = new HttpParams().set("active", String(active)); if (materialType) params = params.set("materialType", materialType); return this.http.get<OperatorMaterialDto[]>(`${this.base()}/materials`, { params }); }
  createUom(request: { code: string; name: string; dimension: string; active?: boolean; uneceCode?: string }): Observable<OperatorUomDto> { return this.http.post<OperatorUomDto>(`${this.base()}/uoms`, request); }
  updateUom(id: string, request: { code: string; name: string; dimension: string; active: boolean; uneceCode?: string }): Observable<OperatorUomDto> { return this.http.patch<OperatorUomDto>(`${this.base()}/uoms/${id}`, request); }
  getUomConversions(active = true): Observable<HisHopeUomConversionDto[]> { return this.http.get<HisHopeUomConversionDto[]>(`${this.base()}/uom-conversions`, { params: { active: String(active) } }); }
  createUomConversion(request: { fromCode: string; toCode: string; factor: number; active?: boolean }): Observable<HisHopeUomConversionDto> { return this.http.post<HisHopeUomConversionDto>(`${this.base()}/uom-conversions`, request); }
  updateUomConversion(id: string, request: { fromCode: string; toCode: string; factor: number; active: boolean }): Observable<HisHopeUomConversionDto> { return this.http.patch<HisHopeUomConversionDto>(`${this.base()}/uom-conversions/${id}`, request); }
  createMaterial(request: { sku: string; name: string; baseUomCode: string; materialType?: string; active?: boolean; gtin?: string; hsCode?: string }): Observable<OperatorMaterialDto> { return this.http.post<OperatorMaterialDto>(`${this.base()}/materials`, request); }
  updateMaterial(id: string, request: { name: string; baseUomCode: string; materialType: string; active: boolean; gtin?: string; hsCode?: string }): Observable<OperatorMaterialDto> { return this.http.patch<OperatorMaterialDto>(`${this.base()}/materials/${id}`, request); }
  getProducts(active = true): Observable<OperatorProductDto[]> { return this.http.get<OperatorProductDto[]>(`${this.base()}/products`, { params: { active: String(active) } }); }
  createProduct(request: { sku: string; name: string; baseUomCode: string; active?: boolean; gtin?: string; hsCode?: string }): Observable<OperatorProductDto> { return this.http.post<OperatorProductDto>(`${this.base()}/products`, request); }
  updateProduct(id: string, request: { name: string; baseUomCode: string; active: boolean; gtin?: string; hsCode?: string }): Observable<OperatorProductDto> { return this.http.patch<OperatorProductDto>(`${this.base()}/products/${id}`, request); }

  /** The tenant's GS1 company prefix and company GLN (both null until set). */
  getGs1Settings(): Observable<Gs1SettingsDto> { return this.http.get<Gs1SettingsDto>(`${this.base()}/gs1/settings`); }
  updateGs1Settings(request: { companyPrefix: string | null; companyGln: string | null }): Observable<Gs1SettingsDto> { return this.http.put<Gs1SettingsDto>(`${this.base()}/gs1/settings`, request); }
  /** The next free GTIN-13 under the company prefix (409 gs1_prefix_not_configured when none is set). Nothing is reserved. */
  suggestProductGtin(): Observable<Gs1GtinSuggestionDto> { return this.http.get<Gs1GtinSuggestionDto>(`${this.base()}/gs1/gtin-suggestion`); }
  getUneceUnits(): Observable<ReferenceCodeDto[]> { return this.http.get<ReferenceCodeDto[]>(`${this.base()}/reference/unece-units`); }
  getCountries(): Observable<ReferenceCodeDto[]> { return this.http.get<ReferenceCodeDto[]>(`${this.base()}/reference/countries`); }

  createSupplier(request: { code: string; name: string; active?: boolean; legalName?: string; taxIdentificationNumber?: string; contactName?: string; contactEmail?: string; contactPhone?: string; countryCode?: string; address?: string; riskLevel?: string; gln?: string }): Observable<OperatorSupplierDto> {
    return this.http.post<OperatorSupplierDto>(`${this.base()}/suppliers`, request);
  }

  updateSupplier(supplierId: string, request: { code: string; name: string; active: boolean; legalName?: string; taxIdentificationNumber?: string; contactName?: string; contactEmail?: string; contactPhone?: string; countryCode?: string; address?: string; riskLevel?: string; gln?: string }, version?: RowVersionSource): Observable<OperatorSupplierDto> {
    return this.http.patch<OperatorSupplierDto>(`${this.base()}/suppliers/${supplierId}`, request, { context: ifMatch(version) });
  }

  updateSupplierApproval(supplierId: string, status: string, notes?: string, version?: RowVersionSource): Observable<HisHopeSupplierDto> {
    return this.http.post<HisHopeSupplierDto>(`${this.base()}/suppliers/${supplierId}/approval`, { status, notes }, { context: ifMatch(version) });
  }

  getSupplierCertificates(supplierId: string, limit = 100): Observable<HisHopeSupplierCertificateDto[]> {
    return this.http.get<HisHopeSupplierCertificateDto[]>(`${this.base()}/suppliers/${supplierId}/certificates`, { params: { limit } });
  }

  createSupplierCertificate(supplierId: string, request: { certificateType: string; certificateNumber: string; issuer: string; issuedAt: string; expiresAt: string; evidenceReference?: string }): Observable<HisHopeSupplierCertificateDto> {
    return this.http.post<HisHopeSupplierCertificateDto>(`${this.base()}/suppliers/${supplierId}/certificates`, request);
  }

  getSupplierMaterialApprovals(supplierId: string, limit = 100): Observable<HisHopeSupplierMaterialApprovalDto[]> {
    return this.http.get<HisHopeSupplierMaterialApprovalDto[]>(`${this.base()}/suppliers/${supplierId}/material-approvals`, { params: { limit } });
  }

  createSupplierMaterialApproval(supplierId: string, request: { materialSku: string; approvedUom: string; effectiveFrom: string; effectiveTo?: string; notes?: string }): Observable<HisHopeSupplierMaterialApprovalDto> {
    return this.http.post<HisHopeSupplierMaterialApprovalDto>(`${this.base()}/suppliers/${supplierId}/material-approvals`, request);
  }

  getSupplierRfqs(status?: string): Observable<HisHopeSupplierRfqDto[]> { let params = new HttpParams(); if (status) params = params.set("status", status); return this.http.get<HisHopeSupplierRfqDto[]>(`${this.base()}/supplier-rfqs`, { params }); }
  createSupplierRfq(request: { rfqNumber: string; materialSku: string; quantity: number; uom: string; neededBy?: string }): Observable<HisHopeSupplierRfqDto> { return this.http.post<HisHopeSupplierRfqDto>(`${this.base()}/supplier-rfqs`, request); }
  createSupplierQuotation(rfqId: string, request: { supplierRfqId: string; supplierId: string; unitPrice: number; currency: string; leadTimeDays: number; notes?: string }): Observable<HisHopeSupplierQuotationDto> { return this.http.post<HisHopeSupplierQuotationDto>(`${this.base()}/supplier-rfqs/${rfqId}/quotations`, request); }
  cancelProductionBatch(batchId: string, version?: RowVersionSource): Observable<HisHopeProductionBatchDto> { return this.http.post<HisHopeProductionBatchDto>(`${this.base()}/production-batches/${batchId}/cancel`, {}, { context: ifMatch(version) }); }
  getSupplierQuotations(rfqId: string): Observable<HisHopeSupplierQuotationDto[]> { return this.http.get<HisHopeSupplierQuotationDto[]>(`${this.base()}/supplier-rfqs/${rfqId}/quotations`); }
  updateSupplierQuotationStatus(quotationId: string, status: string): Observable<HisHopeSupplierQuotationDto> { return this.http.post<HisHopeSupplierQuotationDto>(`${this.base()}/supplier-quotations/${quotationId}/status`, { status, actor: "operator" }); }
  updateMachine(machineId: string, request: { code: string; name: string; status: string; nextMaintenanceAt?: string; active: boolean }): Observable<HisHopeManufacturingMachineDto> { return this.http.patch<HisHopeManufacturingMachineDto>(`${this.base()}/machines/${machineId}`, request); }
  getCapas(status?: string): Observable<HisHopeCapaDto[]> { let params = new HttpParams(); if (status) params = params.set("status", status); return this.http.get<HisHopeCapaDto[]>(`${this.base()}/capas`, { params }); }
  createCapa(request: { deviationId?: string; supplierId?: string; title: string; problemDescription: string; rootCause: string; correctiveAction: string; preventiveAction: string; owner: string; dueAt?: string }): Observable<HisHopeCapaDto> { return this.http.post<HisHopeCapaDto>(`${this.base()}/capas`, request); }
  updateCapaStatus(capaId: string, status: string, actor: string, notes?: string, version?: RowVersionSource): Observable<HisHopeCapaDto> { return this.http.post<HisHopeCapaDto>(`${this.base()}/capas/${capaId}/status`, { status, actor, notes }, { context: ifMatch(version) }); }
  getSupplierEvaluations(supplierId?: string): Observable<HisHopeSupplierEvaluationDto[]> { let params = new HttpParams(); if (supplierId) params = params.set("supplierId", supplierId); return this.http.get<HisHopeSupplierEvaluationDto[]>(`${this.base()}/supplier-evaluations`, { params }); }
  createSupplierEvaluation(request: { supplierId: string; score: number; qualityNotes?: string; deliveryNotes?: string; notes?: string }): Observable<HisHopeSupplierEvaluationDto> { return this.http.post<HisHopeSupplierEvaluationDto>(`${this.base()}/supplier-evaluations`, request); }

  getPurchaseOrders(status?: string): Observable<HisHopePurchaseOrderDto[]> {
    let params = new HttpParams();
    if (status) params = params.set("status", status);
    return this.http.get<HisHopePurchaseOrderDto[]>(
      `${this.base()}/purchase-orders`,
      { params },
    );
  }

  updatePurchaseOrderStatus(purchaseOrderId: string, status: string, actor = "operator", version?: RowVersionSource): Observable<HisHopePurchaseOrderDto> {
    return this.http.post<HisHopePurchaseOrderDto>(`${this.base()}/purchase-orders/${purchaseOrderId}/status`, { status, actor }, { context: ifMatch(version) });
  }

  createPurchaseOrder(request: {
    supplierId: string;
    orderNumber: string;
    currency: string;
    expectedAt?: string;
    status?: string;
    lines: Array<{ materialSku: string; orderedQuantity: number; uom: string; unitPrice: number }>;
  }): Observable<HisHopePurchaseOrderDto> {
    return this.http.post<HisHopePurchaseOrderDto>(`${this.base()}/purchase-orders`, request);
  }

  receiveInboundLot(
    purchaseOrderId: string,
    request: {
      purchaseOrderId: string;
      purchaseOrderLineId: string;
      materialSku: string;
      receiptNumber: string;
      supplierLotCode: string;
      facilityId: string;
      quantity: number;
      expiryDate?: string;
      receivedAt?: string;
      traceabilityLotCode?: string;
      originCountryCode?: string;
      manufacturedOn?: string;
      storageLocationCode?: string;
      deliveryNoteNumber?: string;
      carrierName?: string;
      vehicleReference?: string;
      temperatureOnReceiptC?: number;
      certificateOfAnalysisReference?: string;
      receivedBy?: string;
      acceptedQuantity?: number;
      rejectedQuantity?: number;
    },
  ): Observable<HisHopeInboundReceiptDto> {
    return this.http.post<HisHopeInboundReceiptDto>(
      `${this.base()}/purchase-orders/${purchaseOrderId}/receipts`,
      request,
    );
  }

  receiveInboundBatch(purchaseOrderId: string, receipts: Array<{ purchaseOrderId: string; purchaseOrderLineId: string; materialSku: string; receiptNumber: string; supplierLotCode: string; facilityId: string; quantity: number; expiryDate?: string; traceabilityLotCode?: string; originCountryCode?: string; storageLocationCode?: string; deliveryNoteNumber?: string; certificateOfAnalysisReference?: string; receivedBy?: string; acceptedQuantity?: number; rejectedQuantity?: number }>): Observable<HisHopeInboundReceiptDto[]> {
    return this.http.post<HisHopeInboundReceiptDto[]>(`${this.base()}/purchase-orders/${purchaseOrderId}/receipts/batch`, { receipts });
  }

  getInboundReceipts(purchaseOrderId?: string): Observable<HisHopeInboundReceiptDto[]> {
    let params = new HttpParams();
    if (purchaseOrderId) params = params.set("purchaseOrderId", purchaseOrderId);
    return this.http.get<HisHopeInboundReceiptDto[]>(`${this.base()}/inbound-receipts`, { params });
  }

  // Plan 2.5: server-side pages (page, pageSize, q) of the big operator lists. Each answers
  // PagedResult; an older ManufacturingService answers the legacy array, which getPage turns into one page.
  getProductionOrdersPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopeProductionOrderDto>> { return this.getPage("production-orders", request, filters); }
  getProductionBatchesPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopeProductionBatchDto>> { return this.getPage("production-batches", request, filters); }
  getDeviationsPage(request: ManufacturingPageRequest, filters: { productionBatchId?: string; status?: string } = {}): Observable<ManufacturingPage<HisHopeManufacturingDeviationDto>> { return this.getPage("deviations", request, filters); }
  getCapasPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopeCapaDto>> { return this.getPage("capas", request, filters); }
  getPurchaseOrdersPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopePurchaseOrderDto>> { return this.getPage("purchase-orders", request, filters); }
  getSuppliersPage(request: ManufacturingPageRequest, filters: { active?: boolean } = {}): Observable<ManufacturingPage<OperatorSupplierDto>> { return this.getPage("suppliers", request, filters); }
  getSupplierRfqsPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopeSupplierRfqDto>> { return this.getPage("supplier-rfqs", request, filters); }
  getMaterialsPage(request: ManufacturingPageRequest, filters: { materialType?: string; active?: boolean } = { active: true }): Observable<ManufacturingPage<OperatorMaterialDto>> { return this.getPage("materials", request, filters); }
  getProductsPage(request: ManufacturingPageRequest, filters: { active?: boolean } = { active: true }): Observable<ManufacturingPage<OperatorProductDto>> { return this.getPage("products", request, filters); }
  getRecipesPage(request: ManufacturingPageRequest, filters: { productSku?: string; active?: boolean } = {}): Observable<ManufacturingPage<HisHopeRecipeDto>> { return this.getPage("recipes", request, filters); }
  getProductSpecificationsPage(request: ManufacturingPageRequest, filters: { productSku?: string; status?: string } = {}): Observable<ManufacturingPage<HisHopeProductSpecificationDto>> { return this.getPage("product-specifications", request, filters); }
  getQualityInspectionsPage(request: ManufacturingPageRequest, filters: { lotId?: string; status?: string } = {}): Observable<ManufacturingPage<HisHopeQualityInspectionDto>> { return this.getPage("quality-inspections", request, filters); }
  getQualitySamplesPage(request: ManufacturingPageRequest, filters: { inspectionId?: string; disposition?: string } = {}): Observable<ManufacturingPage<HisHopeQualitySampleDto>> { return this.getPage("quality-samples", request, filters); }
  getMachinesPage(request: ManufacturingPageRequest, filters: { status?: string } = {}): Observable<ManufacturingPage<HisHopeManufacturingMachineDto>> { return this.getPage("machines", request, filters); }
  getMaintenanceWorkOrdersPage(request: ManufacturingPageRequest, filters: { machineId?: string; status?: string } = {}): Observable<ManufacturingPage<HisHopeMaintenanceWorkOrderDto>> { return this.getPage("maintenance-work-orders", request, filters); }
  getInventoryTransactionsPage(request: ManufacturingPageRequest, filters: { lotId?: string; transactionType?: string } = {}): Observable<ManufacturingPage<HisHopeInventoryTransactionDto>> { return this.getPage("inventory-transactions", request, filters); }

  /** GET `{path}?page&pageSize&q&filters`, normalized to one page whether the API pages or not. */
  private getPage<T>(path: string, request: ManufacturingPageRequest, filters: ListFilters = {}): Observable<ManufacturingPage<T>> {
    let params = new HttpParams().set("page", String(request.page)).set("pageSize", String(request.pageSize));
    if (request.q?.trim()) params = params.set("q", request.q.trim());
    for (const [name, value] of Object.entries(filters)) {
      if (value !== undefined && value !== null && value !== "") params = params.set(name, String(value));
    }
    return this.http
      .get<ManufacturingPage<T> | T[]>(`${this.base()}/${path}`, { params })
      .pipe(map((result) => toManufacturingPage(result, request)));
  }

  private base(): string {
    const url = manufacturingBaseUrl();
    if (!url) {
      throw new Error("Manufacturing API is not configured for this shell.");
    }
    return url;
  }
}
