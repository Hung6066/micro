import type {
  HisHopeLotDto,
  HisHopeManufacturingMachineDto,
  HisHopeProductionBatchDto,
  HisHopeProductionOrderDto,
  HisHopeSupplierDto,
} from "@his-hope/frontend-foundation/contracts";

/** Labels the `<op-entity-picker>` pickers show for a row (codes first, so typed codes are easy to spot). */

function quantity(value: number, locale: string): string {
  return Number.isFinite(value) ? value.toLocaleString(locale || undefined, { maximumFractionDigits: 3 }) : "";
}

export function productionOrderPickerLabel(order: HisHopeProductionOrderDto): string {
  return `${order.orderNumber} · ${order.productSku}`;
}

export function productionBatchPickerLabel(batch: HisHopeProductionBatchDto, locale: string, status?: string): string {
  return [batch.batchNumber, quantity(batch.plannedQuantity, locale), status].filter(Boolean).join(" · ");
}

/** Lot code (when the API sends it), SKU and quantity, optionally the disposition. */
export function lotPickerLabel(lot: HisHopeLotDto, locale: string, disposition?: string): string {
  const code = (lot as HisHopeLotDto & { lotCode?: string | null }).lotCode?.trim();
  return [code, lot.sku, `${quantity(lot.quantity, locale)} ${lot.uom}`.trim(), disposition].filter(Boolean).join(" · ");
}

export function supplierPickerLabel(supplier: HisHopeSupplierDto): string {
  return `${supplier.code} · ${supplier.name}`;
}

export function machinePickerLabel(machine: HisHopeManufacturingMachineDto): string {
  return `${machine.code} · ${machine.name}`;
}
