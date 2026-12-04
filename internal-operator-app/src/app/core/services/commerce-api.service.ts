import { Injectable, inject } from "@angular/core";
import { HttpClient, HttpParams } from "@angular/common/http";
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

  respondToRfq(rfqId: string, body: HisHopeRespondCommerceRfqRequest) {
    return this.http.patch<HisHopeCommerceRfqDto>(`${this.base}/rfqs/${encodeURIComponent(rfqId)}/respond`, body);
  }

  getCustomers(search: string, page: number, pageSize = 50) {
    let params = new HttpParams().set("page", String(page)).set("pageSize", String(pageSize));
    if (search.trim()) params = params.set("search", search.trim());
    return this.http.get<CommerceCustomerPage>(`${this.base}/admin/customers`, { params });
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

  updateProduct(productId: string, body: UpsertCommerceProductRequest) {
    return this.http.put<CommerceProduct>(`${this.base}/admin/products/${productId}`, body);
  }
}
