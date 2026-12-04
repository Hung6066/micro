import type {
  HisHopeCapaDto,
  HisHopeLotDto,
  HisHopeManufacturingDeviationDto,
  HisHopeProductionBatchDto,
  HisHopeProductionOrderDto,
  HisHopePurchaseOrderDto,
  HisHopeQualityInspectionDto,
} from "@his-hope/frontend-foundation/contracts";
import type { PrintableList } from "./operator-print.service";

/** Formats values for paper in the operator's locale and time zone. */
export interface PrintFormatter {
  number(value: number | null | undefined): string;
  date(value: string | null | undefined): string;
  dateTime(value: string | null | undefined): string;
}

/** A printed column: translated header (`labelKey`, English `label` as fallback) and the cell text. */
export interface PrintColumn<T = unknown> {
  labelKey: string;
  label: string;
  value: (row: T, format: PrintFormatter) => string;
}

/** What a printed list is called and which columns it has. */
export interface ListPrintDefinition<T = unknown> {
  titleKey: string;
  title: string;
  columns: PrintColumn<T>[];
}

/** The lot list carries more than `HisHopeLotDto` declares (the API's LotDto); printed when present. */
type LotRow = HisHopeLotDto & Partial<{ lotCode: string; lotType: string; qualityStatus: string; manufacturedOn: string | null; storageLocationCode: string | null }>;

const text = (value: string | number | null | undefined): string => (value === null || value === undefined ? "" : String(value));
const sum = (values: number[]): number => values.reduce((total, value) => total + (Number.isFinite(value) ? value : 0), 0);

const lots: ListPrintDefinition<LotRow> = {
  titleKey: "operator.print.title.lots", title: "Inventory lots",
  columns: [
    { labelKey: "operator.print.col.lotCode", label: "Lot", value: (x) => text(x.lotCode) },
    { labelKey: "operator.print.col.sku", label: "SKU", value: (x) => text(x.sku) },
    { labelKey: "operator.print.col.lotType", label: "Lot type", value: (x) => text(x.lotType) },
    { labelKey: "operator.print.col.quantity", label: "Quantity", value: (x, f) => `${f.number(x.quantity)} ${text(x.uom)}`.trim() },
    { labelKey: "operator.print.col.disposition", label: "Disposition", value: (x) => text(x.disposition) },
    { labelKey: "operator.print.col.qualityStatus", label: "Quality", value: (x) => text(x.qualityStatus) },
    { labelKey: "operator.print.col.manufacturedOn", label: "Manufactured", value: (x, f) => f.date(x.manufacturedOn) },
    { labelKey: "operator.print.col.bestBefore", label: "Best before", value: (x, f) => f.date(x.bestBefore) },
    { labelKey: "operator.print.col.location", label: "Location", value: (x) => text(x.storageLocationCode) },
    { labelKey: "operator.print.col.createdAt", label: "Created", value: (x, f) => f.dateTime(x.createdAt) },
  ],
};

const productionOrders: ListPrintDefinition<HisHopeProductionOrderDto> = {
  titleKey: "operator.print.title.productionOrders", title: "Production orders",
  columns: [
    { labelKey: "operator.print.col.orderNumber", label: "Order", value: (x) => text(x.orderNumber) },
    { labelKey: "operator.print.col.productSku", label: "Product SKU", value: (x) => text(x.productSku) },
    { labelKey: "operator.print.col.recipeVersion", label: "Recipe version", value: (x) => text(x.recipeVersion) },
    { labelKey: "operator.print.col.targetQuantity", label: "Target quantity", value: (x, f) => `${f.number(x.targetQuantity)} ${text(x.outputUom)}`.trim() },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.createdAt", label: "Created", value: (x, f) => f.dateTime(x.createdAt) },
    { labelKey: "operator.print.col.releasedAt", label: "Released", value: (x, f) => f.dateTime(x.releasedAt) },
  ],
};

const productionBatches: ListPrintDefinition<HisHopeProductionBatchDto> = {
  titleKey: "operator.print.title.productionBatches", title: "Production batches",
  columns: [
    { labelKey: "operator.print.col.batchNumber", label: "Batch", value: (x) => text(x.batchNumber) },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.plannedQuantity", label: "Planned quantity", value: (x, f) => f.number(x.plannedQuantity) },
    { labelKey: "operator.print.col.actualOutput", label: "Actual output", value: (x, f) => f.number(x.actualOutputQuantity) },
    { labelKey: "operator.print.col.operations", label: "Operations", value: (x) => text(x.operations?.length ?? 0) },
    { labelKey: "operator.print.col.createdAt", label: "Created", value: (x, f) => f.dateTime(x.createdAt) },
    { labelKey: "operator.print.col.startedAt", label: "Started", value: (x, f) => f.dateTime(x.startedAt) },
    { labelKey: "operator.print.col.completedAt", label: "Completed", value: (x, f) => f.dateTime(x.completedAt) },
  ],
};

const qualityInspections: ListPrintDefinition<HisHopeQualityInspectionDto> = {
  titleKey: "operator.print.title.qualityInspections", title: "Quality inspections",
  columns: [
    { labelKey: "operator.print.col.inspectedAt", label: "Inspected", value: (x, f) => f.dateTime(x.inspectedAt) },
    { labelKey: "operator.print.col.lotId", label: "Lot ID", value: (x) => text(x.lotId) },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.moisture", label: "Moisture %", value: (x, f) => f.number(x.moisturePercent) },
    { labelKey: "operator.print.col.inspector", label: "Inspector", value: (x) => text(x.inspector) },
    { labelKey: "operator.print.col.specification", label: "Specification", value: (x) => text(x.specificationReference) },
    { labelKey: "operator.print.col.failedTests", label: "Failed tests", value: (x) => (x.results ?? []).filter((r) => String(r.result ?? "").toLowerCase() !== "pass").map((r) => r.testCode).join("; ") },
    { labelKey: "operator.print.col.notes", label: "Notes", value: (x) => text(x.notes) },
  ],
};

const deviations: ListPrintDefinition<HisHopeManufacturingDeviationDto> = {
  titleKey: "operator.print.title.deviations", title: "Deviations",
  columns: [
    { labelKey: "operator.print.col.createdAt", label: "Created", value: (x, f) => f.dateTime(x.createdAt) },
    { labelKey: "operator.print.col.type", label: "Type", value: (x) => text(x.type) },
    { labelKey: "operator.print.col.description", label: "Description", value: (x) => text(x.description) },
    { labelKey: "operator.print.col.impact", label: "Impact", value: (x) => text(x.impact) },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.requestedBy", label: "Requested by", value: (x) => text(x.requestedBy) },
    { labelKey: "operator.print.col.approvedBy", label: "Approved by", value: (x) => text(x.approvedBy) },
    { labelKey: "operator.print.col.resolution", label: "Resolution", value: (x) => text(x.resolutionNotes) },
    { labelKey: "operator.print.col.closedAt", label: "Closed", value: (x, f) => f.dateTime(x.closedAt) },
  ],
};

const capas: ListPrintDefinition<HisHopeCapaDto> = {
  titleKey: "operator.print.title.capas", title: "CAPA",
  columns: [
    { labelKey: "operator.print.col.title", label: "Title", value: (x) => text(x.title) },
    { labelKey: "operator.print.col.problem", label: "Problem", value: (x) => text(x.problemDescription) },
    { labelKey: "operator.print.col.rootCause", label: "Root cause", value: (x) => text(x.rootCause) },
    { labelKey: "operator.print.col.correctiveAction", label: "Corrective action", value: (x) => text(x.correctiveAction) },
    { labelKey: "operator.print.col.preventiveAction", label: "Preventive action", value: (x) => text(x.preventiveAction) },
    { labelKey: "operator.print.col.owner", label: "Owner", value: (x) => text(x.owner) },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.dueAt", label: "Due", value: (x, f) => f.dateTime(x.dueAt) },
    { labelKey: "operator.print.col.closedAt", label: "Closed", value: (x, f) => f.dateTime(x.closedAt) },
  ],
};

const purchaseOrders: ListPrintDefinition<HisHopePurchaseOrderDto> = {
  titleKey: "operator.print.title.purchaseOrders", title: "Purchase orders",
  columns: [
    { labelKey: "operator.print.col.purchaseOrder", label: "Purchase order", value: (x) => text(x.orderNumber) },
    { labelKey: "operator.print.col.supplier", label: "Supplier", value: (x) => [x.supplierCode, x.supplierName].filter(Boolean).join(" · ") },
    { labelKey: "operator.print.col.status", label: "Status", value: (x) => text(x.status) },
    { labelKey: "operator.print.col.lines", label: "Lines", value: (x) => text(x.lines?.length ?? 0) },
    { labelKey: "operator.print.col.orderedQuantity", label: "Ordered quantity", value: (x, f) => f.number(sum((x.lines ?? []).map((l) => l.orderedQuantity))) },
    { labelKey: "operator.print.col.receivedQuantity", label: "Received quantity", value: (x, f) => f.number(sum((x.lines ?? []).map((l) => l.receivedQuantity))) },
    { labelKey: "operator.print.col.amount", label: "Amount", value: (x, f) => `${f.number(sum((x.lines ?? []).map((l) => l.orderedQuantity * l.unitPrice)))} ${text(x.currency)}`.trim() },
    { labelKey: "operator.print.col.orderedAt", label: "Ordered", value: (x, f) => f.dateTime(x.orderedAt) },
    { labelKey: "operator.print.col.expectedAt", label: "Expected", value: (x, f) => f.dateTime(x.expectedAt) },
  ],
};

/** Printed columns of each list; they follow the CSV export of the same list. */
export const LIST_PRINT_DEFINITIONS: Record<PrintableList, ListPrintDefinition<unknown>> = {
  "lots": lots as unknown as ListPrintDefinition<unknown>,
  "production-orders": productionOrders as unknown as ListPrintDefinition<unknown>,
  "production-batches": productionBatches as unknown as ListPrintDefinition<unknown>,
  "quality-inspections": qualityInspections as unknown as ListPrintDefinition<unknown>,
  "deviations": deviations as unknown as ListPrintDefinition<unknown>,
  "capas": capas as unknown as ListPrintDefinition<unknown>,
  "purchase-orders": purchaseOrders as unknown as ListPrintDefinition<unknown>,
};
