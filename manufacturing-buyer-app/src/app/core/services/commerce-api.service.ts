import { Injectable, inject } from "@angular/core";
import { HttpClient, HttpHeaders } from "@angular/common/http";
import { map } from "rxjs";
import {
  HisHopeCommerceProductCatalogItemDto,
  HisHopeCommerceRfqDto,
  HisHopeCommerceRfqListResponse,
  HisHopeCreateCommerceRfqRequest,
} from "@his-hope/frontend-foundation/contracts";
import { environment } from "../../../environments/environment";

/** The API also returns media and packaging fields the shared contract does not list yet. */
export type ProductCatalogItem = HisHopeCommerceProductCatalogItemDto & {
  category?: string;
  packSize?: string;
  imageUrl?: string;
  galleryImageUrls?: string[];
  salesUomCode?: string;
  foodLabel?: FoodLabel | null;
};
export type Product = ProductCatalogItem & { unitPrice: number };
export type Rfq = HisHopeCommerceRfqDto;

/** Storefront product before sign-in: retail (list) price only. */
/** Food label as printed on the pack (entered by Nacoms from the real label). */
export interface FoodLabel {
  ingredients: string;
  netContent: string;
  shelfLife: string;
  storage: string;
  usage: string;
  origin: string;
  manufacturer: string;
  foodSafetyDeclaration: string;
  allergens: string;
}

export interface PublicProduct {
  id: string;
  sku: string;
  name: string;
  description: string;
  listUnitPrice: number;
  minOrderQty: number;
  supportsPrivateLabel: boolean;
  supportsExport: boolean;
  category: string;
  packSize: string;
  imageUrl: string;
  galleryImageUrls: string[];
  salesUomCode: string;
  foodLabel?: FoodLabel | null;
}

export interface CartLine {
  productId: string;
  quantity: number;
}

export interface OrderLine {
  productId: string;
  sku: string;
  name: string;
  quantity: number;
  unitPrice: number;
}

export interface Order {
  id: string;
  tenantKey: string;
  buyerUserId: string;
  status: string;
  totalAmount: number;
  createdAt: string;
  lines: OrderLine[];
  /** ISO 4217 code of every amount (VND). */
  currency?: string;
  /** VAT rate in force when the order was placed (0.08 = 8 %). */
  vatRate?: number;
  /** VAT part of totalAmount. */
  vatAmount?: number;
  poNumber?: string;
  deliveryAddress?: string;
  deliveryNote?: string;
  /** Included in totalAmount. */
  shippingFee?: number;
  shippingProvince?: string;
  /** bank_transfer, cod or company_credit. */
  paymentMethod?: string;
  /** Version of the storefront terms the buyer accepted. */
  termsVersion?: string;
  organizationId?: string | null;
  approvalStatus?: string;
}

export interface Profile {
  userId: string;
  tenantKey: string;
  displayName: string;
  email: string;
  phone: string;
  companyName: string;
  /** Vietnamese tax code (MST) for VAT invoices. */
  taxCode?: string;
  /** Registered company address; the default delivery address. */
  companyAddress?: string;
}

/** Purchase details the buyer's company puts on an order. */
export interface CheckoutDetails {
  poNumber?: string;
  deliveryAddress?: string;
  note?: string;
  /** Address from the company's book; replaces deliveryAddress. */
  shippingAddressId?: string;
  /** One of the 34 province-level units; decides the shipping fee. */
  province?: string;
  paymentMethod?: string;
  acceptTerms?: boolean;
  termsVersion?: string;
}

/** Shown before the buyer confirms: goods, VAT, shipping and the amount to pay. */
export interface CheckoutQuote {
  goodsTotal: number;
  vatAmount: number;
  shippingFee: number;
  total: number;
  currency: string;
  province: string;
  freeShippingFrom: number | null;
  remainingForFreeShipping: number | null;
  paymentMethods: string[];
  lines: { productId: string; sku: string; name: string; quantity: number; unitPrice: number; uom?: string | null; lineTotal: number }[];
}

export interface ShippingProvinces {
  items: string[];
  local: string[];
  localFee: number;
  otherFee: number;
  freeFrom: number | null;
}

export interface Complaint {
  id: string;
  orderId: string | null;
  category: string;
  message: string;
  contactPhone: string;
  status: "open" | "in_progress" | "resolved" | "rejected";
  resolution: string;
  createdAt: string;
  updatedAt: string;
  resolvedAt: string | null;
}

export interface BuyerCompanyAddress {
  id: string;
  kind: string;
  label: string;
  recipient: string;
  phone: string;
  line: string;
  ward: string;
  province: string;
  isDefault: boolean;
}

export interface BuyerCompanyMember {
  userId: string;
  role: string;
  displayName: string;
  email: string;
}

/** An order of the company waiting for this approver. */
export interface PendingApproval {
  id: string;
  buyerUserId: string;
  totalAmount: number;
  currency: string;
  createdAt: string;
  expiresAt: string;
  requiredApprovals: number;
  poNumber: string;
  lines: OrderLine[];
}

/** GET /commerce/organization: the company being bought for, or { personal: true }. */
export interface BuyerCompanyContext {
  personal: boolean;
  organization?: { id: string; legalName: string; taxCode: string; status: string; priceTier: string; paymentTerms: string; creditLimit: number | null; currency: string };
  role?: string;
  canBuy?: boolean;
  /** Company admin who still has to sign in with an authenticator before managing members. */
  mfaRequired?: boolean;
  addresses?: BuyerCompanyAddress[];
}

export interface NotificationItem {
  id: string;
  title: string;
  message: string;
  createdAt: string;
  isRead: boolean;
}

export interface Availability {
  tenantKey: string;
  sku: string;
  releasedQuantity: number;
  uom: string;
  asOf: string;
}

@Injectable({ providedIn: "root" })
export class CommerceApiService {
  private readonly http = inject(HttpClient);
  private readonly base = environment.commerceApiUrl;
  private readonly manufacturingBase = environment.manufacturingApiUrl;

  getProducts() {
    return this.http
      .get<{ items: ProductCatalogItem[] }>(`${this.base}/products`)
      .pipe(
        map((response) => ({
          items: response.items.map((item) => ({ ...item, unitPrice: item.effectiveUnitPrice })),
        })),
      );
  }

  getProduct(productId: string) {
    return this.http
      .get<ProductCatalogItem>(`${this.base}/products/${encodeURIComponent(productId)}`)
      .pipe(map((item) => ({ ...item, unitPrice: item.effectiveUnitPrice })));
  }

  /** Anonymous storefront catalog (retail prices). */
  getPublicProducts() {
    return this.http.get<{ items: PublicProduct[] }>(`${this.base}/public/products`);
  }

  getPublicProduct(productId: string) {
    return this.http.get<PublicProduct>(`${this.base}/public/products/${encodeURIComponent(productId)}`);
  }

  getCart() {
    return this.http.get<{ tenantKey: string; lines: CartLine[] }>(`${this.base}/cart`);
  }

  updateCart(lines: CartLine[]) {
    return this.http.put<{ tenantKey: string; lines: CartLine[] }>(`${this.base}/cart`, { lines });
  }

  /**
   * Places the order from the server-side cart. Pass the same `idempotencyKey` when retrying
   * one checkout: the API then answers with the order the first attempt placed instead of
   * placing a second one.
   */
  checkout(idempotencyKey: string, details: CheckoutDetails = {}) {
    return this.http.post<Order>(`${this.base}/orders`, details, {
      headers: new HttpHeaders({ "Idempotency-Key": idempotencyKey }),
    });
  }

  getShippingProvinces() {
    return this.http.get<ShippingProvinces>(`${this.base}/checkout/provinces`);
  }

  quoteCheckout(body: { province?: string; shippingAddressId?: string }) {
    return this.http.post<CheckoutQuote>(`${this.base}/checkout/quote`, body);
  }

  /** Buyer cancels an order Nacoms has not confirmed yet. */
  cancelOrder(orderId: string, reason = "") {
    return this.http.post<Order>(`${this.base}/orders/${encodeURIComponent(orderId)}/cancel`, { reason });
  }

  createComplaint(body: { orderId?: string | null; category: string; message: string; contactPhone?: string }) {
    return this.http.post<Complaint>(`${this.base}/complaints`, body);
  }

  getComplaints() {
    return this.http.get<{ items: Complaint[] }>(`${this.base}/complaints`);
  }

  getOrders() {
    return this.http.get<{ items: Order[] }>(`${this.base}/orders`);
  }

  getOrder(orderId: string) {
    return this.http.get<Order>(`${this.base}/orders/${encodeURIComponent(orderId)}`);
  }

  getCompanyMembers() {
    return this.http.get<{ items: BuyerCompanyMember[] }>(`${this.base}/organization/members`);
  }

  inviteCompanyMember(email: string, displayName: string, role: string) {
    return this.http.post<{ created: boolean; activationSent: boolean }>(`${this.base}/organization/invitations`, { email, displayName, role });
  }

  getPendingApprovals() {
    return this.http.get<{ items: PendingApproval[] }>(`${this.base}/approvals`);
  }

  decideOrderApproval(orderId: string, decision: "approve" | "reject", comment: string) {
    return this.http.post<{ outcome: string; status?: string }>(`${this.base}/orders/${encodeURIComponent(orderId)}/approval`, { decision, comment });
  }

  getCompanyContext() {
    return this.http.get<BuyerCompanyContext>(`${this.base}/organization`);
  }

  /** Everything Commerce stores about the signed-in person (Decree 13/2023), as a JSON file. */
  downloadMyPersonalData() {
    return this.http.get(`${this.base}/me/personal-data`, { responseType: "blob" });
  }

  getProfile() {
    return this.http.get<Profile>(`${this.base}/profile`);
  }

  updateProfile(body: Pick<Profile, "displayName" | "phone" | "companyName" | "taxCode" | "companyAddress">) {
    return this.http.put<Profile>(`${this.base}/profile`, body);
  }

  getNotifications() {
    return this.http.get<{ items: NotificationItem[] }>(`${this.base}/notifications`);
  }

  markNotificationRead(notificationId: string) {
    return this.http.patch<void>(
      `${this.base}/notifications/${encodeURIComponent(notificationId)}/read`,
      {},
    );
  }

  getRfqs() {
    return this.http.get<HisHopeCommerceRfqListResponse>(`${this.base}/rfqs`);
  }

  getRfq(rfqId: string) {
    return this.http.get<Rfq>(`${this.base}/rfqs/${encodeURIComponent(rfqId)}`);
  }

  /** Same idempotency contract as {@link checkout}: reuse the key when retrying one request. */
  createRfq(body: HisHopeCreateCommerceRfqRequest, idempotencyKey: string) {
    return this.http.post<Rfq>(`${this.base}/rfqs`, body, {
      headers: new HttpHeaders({ "Idempotency-Key": idempotencyKey }),
    });
  }

  /** Places the order an accepted, per-line priced quote describes (at most one order per quote). */
  orderFromQuote(rfqId: string, details: { poNumber?: string; deliveryAddress?: string; note?: string } = {}) {
    return this.http.post<Order>(`${this.base}/rfqs/${encodeURIComponent(rfqId)}/order`, details);
  }

  /** Buyer accepts or rejects an open quote. */
  decideRfq(rfqId: string, decision: "accept" | "reject") {
    return this.http.post<Rfq>(`${this.base}/rfqs/${encodeURIComponent(rfqId)}/decision`, { decision });
  }

  getAvailability(sku: string) {
    return this.http.get<Availability>(`${this.manufacturingBase}/products/${encodeURIComponent(sku)}/availability`);
  }
}
