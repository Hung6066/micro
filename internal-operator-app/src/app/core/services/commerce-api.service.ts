import { Injectable, inject } from "@angular/core";
import { HttpClient, HttpHeaders, HttpParams } from "@angular/common/http";
import {
  HisHopeCommerceRfqDto,
  HisHopeCommerceRfqListResponse,
  HisHopeRespondCommerceRfqRequest,
  HisHopeCommerceOrderListResponse,
} from "@his-hope/frontend-foundation/contracts";
import { environment } from "../../../environments/environment";

/** Selling product as CommerceService stores it (prices, media, sales unit). */
export interface CommerceProduct {
  id: string;
  sku: string;
  name: string;
  description: string;
  unitPrice: number;
  wholesaleUnitPrice: number;
  minOrderQty: number;
  supportsPrivateLabel: boolean;
  supportsExport: boolean;
  tenantKey: string;
  category?: string | null;
  packSize?: string | null;
  imageUrl?: string | null;
  galleryImageUrls?: string[] | null;
  isActive: boolean;
  salesUomCode?: string | null;
  /** Row version; sent back as If-Match so a stale form cannot overwrite someone else's change. */
  version?: number;
  foodLabel?: FoodLabel | null;
}

/** A selling product joined with the factory master row it is linked to by SKU. */
export interface CommerceAdminProduct {
  product: CommerceProduct;
  linkedToManufacturing: boolean;
  manufacturingName?: string | null;
  baseUomCode?: string | null;
  manufacturingActive?: boolean | null;
}

export interface CommerceAdminProductList {
  manufacturingCatalogSynced: boolean;
  items: CommerceAdminProduct[];
}

/** Commerce's read-only mirror of a ManufacturingService product (owner of SKU, name, base unit, active). */
export interface ManufacturingCatalogProduct {
  tenantKey: string;
  sku: string;
  manufacturingProductId: string;
  name: string;
  baseUomCode: string;
  active: boolean;
  updatedAt: string;
}

export interface UpsertCommerceProductRequest {
  sku: string;
  name: string;
  description: string;
  unitPrice: number;
  wholesaleUnitPrice: number;
  minOrderQty: number;
  supportsPrivateLabel: boolean;
  supportsExport: boolean;
  category: string;
  packSize: string;
  imageUrl: string;
  galleryImageUrls: string[];
  isActive: boolean;
  salesUomCode: string;
  foodLabel: FoodLabel;
}

export interface MisaSyncItem {
  id: string;
  target: "amis" | "meinvoice";
  kind: "customer" | "sale" | "receipt" | "invoice";
  sourceKey: string;
  status: "pending" | "sent" | "done" | "failed";
  attempts: number;
  nextAttemptAt: string;
  documentDate: string;
  documentNo: string;
  amount: number;
  lastError: string;
  externalRef: string;
  createdAt: string;
  updatedAt: string;
  sentAt: string | null;
}

export interface MisaStatus {
  enabled: boolean;
  syncFrom: string | null;
  amis: { enabled: boolean; configured: boolean; orgCompanyCode: string; branchConfigured: boolean; bankAccountConfigured: boolean; retailCustomerCode: string; shippingItemCode: string; saleWithOutward: boolean };
  meInvoice: { enabled: boolean; configured: boolean; taxCode: string; invSeries: string; sendEmail: boolean; includePersonalOrders: boolean };
  counts: Record<string, number>;
}

export interface MisaMapping {
  sku: string;
  productName: string;
  active: boolean;
  itemCode: string;
  itemName: string;
  unitName: string;
  stockCode: string;
  itemType: number;
  saleAccount: string;
}

export interface MisaAmisItem {
  code: string;
  name: string;
  unitName: string;
  itemType: number;
  saleAccount: string;
  stockCode: string;
}

export interface CommerceComplaint {
  id: string;
  buyerUserId: string;
  organizationId: string | null;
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

/** Food label as printed on the pack; shown to buyers on the product page. */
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

/** Label fields a pre-packaged food must carry (Nghị định 43/2017, 111/2021). */
export const REQUIRED_FOOD_LABEL_FIELDS: (keyof FoodLabel)[] = ["ingredients", "netContent", "shelfLife", "storage", "origin", "manufacturer", "foodSafetyDeclaration"];

export function emptyFoodLabel(): FoodLabel {
  return { ingredients: "", netContent: "", shelfLife: "", storage: "", usage: "", origin: "", manufacturer: "", foodSafetyDeclaration: "", allergens: "" };
}

/** A buyer's commerce profile as operators see it (GET /commerce/admin/customers). */
export interface CommerceCustomer {
  tenantKey: string;
  userId: string;
  displayName: string;
  email: string;
  phone: string;
  companyName: string;
  priceTier: "standard" | "wholesale" | "distributor" | string;
}

export interface CommerceCustomerPage {
  items: CommerceCustomer[];
  page: number;
  pageSize: number;
  hasMore: boolean;
}

export interface BuyerOrganization {
  id: string;
  code: string;
  legalName: string;
  taxCode: string;
  status: "pending" | "active" | "suspended" | "closed" | string;
  priceTier: string;
  paymentTerms: string;
  creditLimit: number | null;
  currency: string;
  approvalThreshold: number | null;
  secondApprovalThreshold: number | null;
  erpCustomerCode: string;
  createdAt: string;
  updatedAt: string;
  memberCount: number;
}

export interface BuyerOrganizationInput {
  code: string;
  legalName: string;
  taxCode: string;
  priceTier: string;
  paymentTerms: string;
  creditLimit: number | null;
  approvalThreshold: number | null;
  secondApprovalThreshold: number | null;
  erpCustomerCode: string;
  expectedUpdatedAt?: string;
}

export interface BuyerMember {
  organizationId: string;
  userId: string;
  role: string;
  spendingLimit: number | null;
  status: string;
  joinedAt: string;
  displayName: string;
  email: string;
}

export interface BuyerAddress {
  id: string;
  organizationId: string;
  kind: "billing" | "shipping" | string;
  label: string;
  recipient: string;
  phone: string;
  line: string;
  ward: string;
  province: string;
  isDefault: boolean;
  active: boolean;
}

export interface CreditPosition {
  balance: number;
  overdue: number;
  uninvoicedOrders: number;
  exposure: number;
  creditLimit: number | null;
  paymentTerms: string;
  aging: Record<string, number>;
}

/** One line of a bank statement as read from the operator's CSV; amount is positive for money received. */
export interface BankStatementLineInput {
  date: string | null;
  amount: number;
  description: string;
  reference: string;
}

export interface BankStatementImportReport {
  dryRun: boolean;
  matched: number;
  recorded: number;
  alreadyRecorded: number;
  unmatched: number;
  ambiguous: number;
  skipped: number;
  lines: {
    line: number;
    status: "matched" | "unmatched" | "ambiguous" | "skipped" | "recorded" | "already_recorded";
    rule: string;
    organizationId: string | null;
    organizationName: string | null;
    orderId: string | null;
    amount: number;
    reference: string;
    entryId: string | null;
  }[];
}

export interface ReceivableEntry {
  id: string;
  kind: string;
  orderId: string | null;
  reference: string;
  amount: number;
  currency: string;
  occurredAt: string;
  dueAt: string | null;
  recordedBy: string;
  source: string;
  note: string;
}

export interface CreditReviewItem {
  id: string;
  organizationId: string | null;
  buyerUserId: string;
  totalAmount: number;
  currency: string;
  createdAt: string;
  poNumber: string;
  position: CreditPosition | null;
}

export interface BuyerOrganizationDetail {
  organization: BuyerOrganization;
  members: BuyerMember[];
  addresses: BuyerAddress[];
}

@Injectable({ providedIn: "root" })
export class CommerceApiService {
  private readonly http = inject(HttpClient);
  private readonly base = environment.commerceApiUrl;

  getRfqs() {
    return this.http.get<HisHopeCommerceRfqListResponse>(`${this.base}/rfqs`);
  }

  getOrders() {
    return this.http.get<HisHopeCommerceOrderListResponse>(`${this.base}/orders`);
  }

  respondToRfq(rfqId: string, body: HisHopeRespondCommerceRfqRequest, version?: number) {
    return this.http.patch<HisHopeCommerceRfqDto>(`${this.base}/rfqs/${encodeURIComponent(rfqId)}/respond`, body,
      { headers: ifMatch(version) });
  }

  getCustomers(search: string, page: number, pageSize = 50) {
    let params = new HttpParams().set("page", String(page)).set("pageSize", String(pageSize));
    if (search.trim()) params = params.set("search", search.trim());
    return this.http.get<CommerceCustomerPage>(`${this.base}/admin/customers`, { params });
  }

  getOrganizations(search: string, status: string, page: number, pageSize = 50) {
    let params = new HttpParams().set("page", String(page)).set("pageSize", String(pageSize));
    if (search.trim()) params = params.set("search", search.trim());
    if (status) params = params.set("status", status);
    return this.http.get<{ items: BuyerOrganization[]; page: number; pageSize: number; hasMore: boolean }>(
      `${this.base}/admin/organizations`, { params });
  }

  getOrganization(id: string) {
    return this.http.get<BuyerOrganizationDetail>(`${this.base}/admin/organizations/${encodeURIComponent(id)}`);
  }

  createOrganization(body: BuyerOrganizationInput) {
    return this.http.post<BuyerOrganization>(`${this.base}/admin/organizations`, body);
  }

  updateOrganization(id: string, body: BuyerOrganizationInput) {
    return this.http.put<BuyerOrganization>(`${this.base}/admin/organizations/${encodeURIComponent(id)}`, body);
  }

  setOrganizationStatus(id: string, status: string) {
    return this.http.put<BuyerOrganization>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/status`, { status });
  }

  saveOrganizationMember(id: string, userId: string, role: string, spendingLimit: number | null) {
    return this.http.put<BuyerMember>(
      `${this.base}/admin/organizations/${encodeURIComponent(id)}/members/${encodeURIComponent(userId)}`, { role, spendingLimit });
  }

  /** Finds or creates the person's buyer account (activation e-mail for new accounts) and adds them. */
  inviteOrganizationMember(id: string, body: { email: string; displayName: string; role: string; spendingLimit: number | null }) {
    return this.http.post<{ created: boolean; activationSent: boolean }>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/invitations`, body);
  }

  removeOrganizationMember(id: string, userId: string) {
    return this.http.delete<void>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/members/${encodeURIComponent(userId)}`);
  }

  saveOrganizationAddress(id: string, address: Omit<BuyerAddress, "organizationId">) {
    const { id: addressId, ...body } = address;
    return addressId
      ? this.http.put<BuyerAddress>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/addresses/${encodeURIComponent(addressId)}`, body)
      : this.http.post<BuyerAddress>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/addresses`, body);
  }

  getOrganizationCredit(id: string) {
    return this.http.get<{ position: CreditPosition; available: number | null; entries: ReceivableEntry[] }>(
      `${this.base}/admin/organizations/${encodeURIComponent(id)}/credit`);
  }

  recordReceivable(id: string, body: { kind: string; amount: number; reference: string; note: string }) {
    return this.http.post<ReceivableEntry>(`${this.base}/admin/organizations/${encodeURIComponent(id)}/receivables`, body);
  }

  /** Everything Commerce stores about a buyer (Decree 13/2023 access request), as a JSON file. */
  exportCustomerPersonalData(userId: string) {
    return this.http.get(`${this.base}/admin/customers/${encodeURIComponent(userId)}/personal-data`, { responseType: "blob" });
  }

  /** Erases a buyer's personal data; orders and quotes stay as accounting records. */
  eraseCustomerPersonalData(userId: string, reason: string) {
    return this.http.post<{ profileAnonymized: boolean; cartsDeleted: number; notificationsDeleted: number; membershipsRemoved: number; ordersKept: number; rfqsKept: number }>(
      `${this.base}/admin/customers/${encodeURIComponent(userId)}/erase`, { reason });
  }

  getComplaints(status: string, page: number) {
    let params = new HttpParams().set("page", page);
    if (status) params = params.set("status", status);
    return this.http.get<{ items: CommerceComplaint[]; page: number; hasMore: boolean }>(`${this.base}/admin/complaints`, { params });
  }

  answerComplaint(id: string, status: string, resolution: string) {
    return this.http.post<CommerceComplaint>(`${this.base}/admin/complaints/${encodeURIComponent(id)}/answer`, { status, resolution });
  }

  /** MISA AMIS / meInvoice sync: settings summary and counts (no secrets). */
  getMisaStatus() {
    return this.http.get<MisaStatus>(`${this.base}/admin/misa/status`);
  }

  getMisaItems(target: string, status: string, page: number) {
    let params = new HttpParams().set("page", page);
    if (target) params = params.set("target", target);
    if (status) params = params.set("status", status);
    return this.http.get<{ items: MisaSyncItem[]; page: number; hasMore: boolean }>(`${this.base}/admin/misa/items`, { params });
  }

  retryMisaItem(id: string) {
    return this.http.post<void>(`${this.base}/admin/misa/items/${encodeURIComponent(id)}/retry`, {});
  }

  getMisaMappings() {
    return this.http.get<{ items: MisaMapping[] }>(`${this.base}/admin/misa/mappings`);
  }

  saveMisaMapping(sku: string, mapping: Omit<MisaMapping, "sku" | "productName" | "active">) {
    return this.http.put<void>(`${this.base}/admin/misa/mappings/${encodeURIComponent(sku)}`, mapping);
  }

  getMisaAmisItems(refresh = false) {
    return this.http.get<{ items: MisaAmisItem[] }>(`${this.base}/admin/misa/amis-items`, { params: new HttpParams().set("refresh", refresh) });
  }

  checkMisa() {
    return this.http.post<{ amis: { ok: boolean; errorCode: string; errorMessage: string } | null; meInvoice: { ok: boolean; errorCode: string; errorMessage: string } | null }>(`${this.base}/admin/misa/check`, {});
  }

  /** Bank statement lines → payments; dryRun only reports the matches. */
  importBankStatement(lines: BankStatementLineInput[], dryRun: boolean) {
    return this.http.post<BankStatementImportReport>(`${this.base}/admin/receivables/bank-statement`, { lines, dryRun });
  }

  /** CSV for MISA AMIS import: customers, sales vouchers or receipts of the period. */
  exportAccounting(kind: "customers" | "sales" | "receipts", from: string, to: string) {
    const params = new HttpParams().set("from", from).set("to", to);
    return this.http.get(`${this.base}/admin/accounting/export/${kind}`, { params, responseType: "blob" });
  }

  getCreditReviews() {
    return this.http.get<{ items: CreditReviewItem[] }>(`${this.base}/admin/credit-reviews`);
  }

  decideCreditReview(orderId: string, decision: "approve" | "refuse", reason: string) {
    return this.http.post<{ id: string; status: string }>(`${this.base}/admin/orders/${encodeURIComponent(orderId)}/credit-review`, { decision, reason });
  }

  /** Changes which unit price a buyer pays; recorded in the commerce audit trail. */
  setCustomerPriceTier(userId: string, priceTier: string) {
    return this.http.put<CommerceCustomer>(
      `${this.base}/admin/customers/${encodeURIComponent(userId)}/price-tier`,
      { priceTier },
    );
  }

  getAdminProducts() {
    return this.http.get<CommerceAdminProductList>(`${this.base}/admin/products`);
  }

  getManufacturingCatalog() {
    return this.http.get<{ items: ManufacturingCatalogProduct[] }>(`${this.base}/admin/manufacturing-products`);
  }

  createProduct(body: UpsertCommerceProductRequest) {
    return this.http.post<CommerceProduct>(`${this.base}/admin/products`, body);
  }

  updateProduct(productId: string, body: UpsertCommerceProductRequest, version?: number) {
    return this.http.put<CommerceProduct>(`${this.base}/admin/products/${productId}`, body, { headers: ifMatch(version) });
  }
}

/** If-Match for optimistic concurrency; no header when the version is unknown (the API then keeps the old behaviour). */
function ifMatch(version?: number): HttpHeaders {
  return typeof version === "number" && version > 0
    ? new HttpHeaders({ "If-Match": `"${version}"` })
    : new HttpHeaders();
}
