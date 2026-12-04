import { Injectable, inject } from "@angular/core";
import { HttpClient, HttpParams } from "@angular/common/http";
import { Observable } from "rxjs";
import { environment } from "../../../environments/environment";

/** Mirrors His.Hope.Contracts.Manufacturing.RecallReportDto (ManufacturingRecallContracts.cs). */
export interface RecallReport {
  tenantKey: string;
  lot: {
    lotId: string; sku: string; lotCode: string; lotType: string; disposition: string; qualityStatus: string;
    quantityOnHand: number; uom: string; manufacturedOn: string | null; bestBefore: string | null;
    receivedAt: string | null; sourceLotCode: string | null;
  };
  oneStepBack: {
    producedBy: { transformationId: string; processStep: string; batchNumber: string | null; batchStatus: string | null; productionOrderNumber: string | null; inputQuantity: number; outputQuantity: number; occurredAt: string }[];
    inputLots: { lotId: string; sku: string; lotCode: string; lotType: string; disposition: string; quantityUsed: number; uom: string; batchNumber: string | null }[];
    supplierReceipts: {
      lotId: string; lotCode: string; receiptNumber: string; receivedAt: string; quantity: number; acceptedQuantity: number; uom: string;
      supplierLotCode: string; deliveryNoteNumber: string | null; supplierCode: string; supplierName: string; supplierContactPhone: string | null;
      purchaseOrderNumber: string; certificateOfAnalysisReference: string | null;
    }[];
  };
  oneStepForward: {
    outputLots: { lotId: string; sku: string; lotCode: string; lotType: string; disposition: string; quantityOnHand: number; uom: string; quantityFromStartingLot: number; processStep: string; batchNumber: string | null; producedAt: string }[];
    productionBatches: { productionBatchId: string; batchNumber: string; status: string; productionOrderNumber: string | null; productSku: string | null; quantityConsumed: number; outputLotCode: string | null; startedAt: string | null; completedAt: string | null }[];
  };
  /** Stock allocated/reserved to customer orders (not necessarily shipped). */
  customerOrders: { salesOrderId: string; customerId: string | null; orderPlacedAt: string | null; lotId: string; lotCode: string; sku: string; relation: string; quantity: number; uom: string; reservationStatus: string; reservedAt: string }[];
  /** What actually left the factory to a customer. Absent from older servers and old drill snapshots: treat as []. */
  shipments?: RecallReportShipment[] | null;
  downstreamImpact: { lotId: string; sku: string; lotCode: string; disposition: string; quantity: number; uom: string; relation: string; batchNumber: string | null }[];
  totals: {
    uom: string; quantityProduced: number; quantityConsumedInProduction: number; quantityInStock: number; quantityAllocated: number;
    inputLotCount: number; outputLotCount: number; supplierCount: number; downstreamLotCount: number; customerOrderCount: number;
    /** Starting lot shipped to customers, in `uom`. Absent on older payloads: treat as 0. */
    quantityShipped?: number | null; shippedOrderCount?: number | null; shippedCustomerCount?: number | null;
  };
  generatedAt: string;
  generatedBy: string;
}

/** Mirrors RecallReportShipmentDto. `quantity` is in the lot's unit (`uom`). */
export interface RecallReportShipment {
  salesOrderId: string; orderNumber: string; customerId: string; customerName: string; shipTo: string | null;
  shippedAt: string; lotId: string; lotCode: string; sku: string; relation: "starting" | "downstream";
  quantity: number; uom: string;
}

/** Mirrors RecallDrillDto. */
export interface RecallDrill {
  id: string; lotId: string; lotCode: string; sku: string; status: string; scenario: string | null; targetMinutes: number;
  startedBy: string; startedAt: string; completedBy: string | null; completedAt: string | null; elapsedSeconds: number;
  withinTarget: boolean | null; completionNotes: string | null; impactedLotCount: number; customerOrderCount: number;
}

@Injectable({ providedIn: "root" })
export class RecallApiService {
  private readonly http = inject(HttpClient);

  report(lotId: string): Observable<RecallReport> {
    return this.http.get<RecallReport>(`${this.base()}/lots/${encodeURIComponent(lotId)}/recall-report`);
  }

  reportCsv(lotId: string): Observable<Blob> {
    return this.http.get(`${this.base()}/lots/${encodeURIComponent(lotId)}/recall-report.csv`, { responseType: "blob" });
  }

  drills(lotId?: string): Observable<RecallDrill[]> {
    let params = new HttpParams().set("limit", "50");
    if (lotId) params = params.set("lotId", lotId);
    return this.http.get<RecallDrill[]>(`${this.base()}/recall-drills`, { params });
  }

  startDrill(lotId: string, scenario: string, targetMinutes: number): Observable<RecallDrill> {
    return this.http.post<RecallDrill>(`${this.base()}/recall-drills`, { lotId, scenario: scenario || null, targetMinutes });
  }

  completeDrill(drillId: string, notes: string): Observable<RecallDrill> {
    return this.http.post<RecallDrill>(`${this.base()}/recall-drills/${encodeURIComponent(drillId)}/complete`, { notes: notes || null });
  }

  private base(): string {
    const url = "manufacturingApiUrl" in environment ? (environment.manufacturingApiUrl as string | undefined) : undefined;
    if (!url) throw new Error("Manufacturing API is not configured for this shell.");
    return url;
  }
}
