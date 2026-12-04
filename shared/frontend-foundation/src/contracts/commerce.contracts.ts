/** Mirrors CommerceService order DTOs (camelCase JSON). */

export interface HisHopeCommerceOrderLineDto {
  productId: string;
  sku: string;
  name: string;
  quantity: number;
  unitPrice: number;
}

export interface HisHopeCommerceOrderDto {
  id: string;
  tenantKey: string;
  buyerUserId: string;
  status: string;
  totalAmount: number;
  createdAt: string;
  lines: HisHopeCommerceOrderLineDto[];
  /** ISO 4217 code of every amount on the order (VND). */
  currency?: string;
  /** VAT rate in force when the order was placed (0.08 = 8 %). */
  vatRate?: number;
  /** VAT part of totalAmount. */
  vatAmount?: number;
  /** The buyer's purchase order number. */
  poNumber?: string;
  deliveryAddress?: string;
  deliveryNote?: string;
}

export interface HisHopeCommerceOrderListResponse {
  items: HisHopeCommerceOrderDto[];
  page?: number;
  pageSize?: number;
  /** Another page exists after this one. */
  hasMore?: boolean;
}

export type HisHopeCommerceOrderStatus =
  | "pending"
  | "confirmed"
  | "shipped"
  | "cancelled"
  | string;

export interface HisHopeCommerceProductCatalogItemDto {
  id: string;
  sku: string;
  name: string;
  description: string;
  effectiveUnitPrice: number;
  listUnitPrice: number;
  wholesaleUnitPrice: number;
  minOrderQty: number;
  supportsPrivateLabel: boolean;
  supportsExport: boolean;
  priceTier: string;
  tenantKey: string;
}

export interface HisHopeCommerceProductListResponse {
  items: HisHopeCommerceProductCatalogItemDto[];
}

export interface HisHopeCommerceRfqLineDto {
  productId: string;
  quantity: number;
  notes?: string | null;
  /** Operator's unit price for this line, when the quote is priced per line. */
  quotedUnitPrice?: number | null;
}

export interface HisHopeCommerceRfqDto {
  id: string;
  tenantKey: string;
  buyerUserId: string;
  status: string;
  message: string;
  quotedTotal?: number | null;
  operatorNotes?: string | null;
  createdAt: string;
  respondedAt?: string | null;
  lines: HisHopeCommerceRfqLineDto[];
  /** Until when the buyer can accept the quote. */
  validUntil?: string | null;
  buyerDecidedAt?: string | null;
  /** Row version for If-Match on the operator's reply. */
  version?: number | null;
  /** Order the accepted quote became. */
  orderId?: string | null;
}

export interface HisHopeCommerceRfqListResponse {
  items: HisHopeCommerceRfqDto[];
}

export interface HisHopeCreateCommerceRfqRequest {
  message: string;
  lines: HisHopeCommerceRfqLineDto[];
}

export interface HisHopeRespondCommerceRfqRequest {
  quotedTotal: number;
  operatorNotes: string;
  status: string;
  /** ISO time the quote stays open until; the API defaults to 14 days. */
  validUntil?: string | null;
  /** Unit price per line; when sent, every line needs one and the total is their sum. */
  linePrices?: { productId: string; unitPrice: number }[] | null;
}
