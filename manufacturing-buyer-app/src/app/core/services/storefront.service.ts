import { Injectable, inject } from "@angular/core";
import { Observable, catchError, map, retry, shareReplay, switchMap, take } from "rxjs";
import { AuthService } from "./auth.service";
import { CommerceApiService, FoodLabel, ProductCatalogItem, PublicProduct } from "./commerce-api.service";
import { productCategoryKey, productImageUrl } from "../utils/product-media.util";

/**
 * One product shape for every storefront page. Visitors see the retail (list) price; a signed-in
 * buyer sees the price of their tier, with the list price kept for comparison.
 */
export interface StoreProduct {
  id: string;
  sku: string;
  name: string;
  description: string;
  price: number;
  listPrice: number;
  /** True when {@link price} is the buyer's own tier price (signed in). */
  tierPrice: boolean;
  minOrderQty: number;
  supportsPrivateLabel: boolean;
  supportsExport: boolean;
  categoryKey: string;
  packSize: string;
  uom: string;
  images: string[];
  foodLabel: FoodLabel | null;
}

@Injectable({ providedIn: "root" })
export class StorefrontService {
  private readonly api = inject(CommerceApiService);
  private readonly auth = inject(AuthService);

  private catalog$?: Observable<StoreProduct[]>;
  private catalogSignedIn?: boolean;

  /** Signed-in state once the BFF session check has finished (never redirects). */
  signedIn(): Observable<boolean> {
    return this.auth.checkAuth().pipe(
      switchMap(() => this.auth.isAuthenticated$),
      take(1),
    );
  }

  products(): Observable<StoreProduct[]> {
    return this.signedIn().pipe(
      switchMap((signedIn) => {
        if (!this.catalog$ || this.catalogSignedIn !== signedIn) {
          this.catalogSignedIn = signedIn;
          const publicCatalog = this.api.getPublicProducts().pipe(
            retry({ count: 1, delay: 1000 }),
            map((response) => response.items.map(fromPublicItem)),
          );
          // Viewing products never needs an account: when the buyer catalog is refused (an account that is not a
          // buyer, a session that just expired) the visitor still sees the public retail catalog.
          this.catalog$ = (signedIn
            ? this.api.getProducts().pipe(
                map((response) => response.items.map(fromBuyerItem)),
                catchError(() => publicCatalog),
              )
            : publicCatalog
          ).pipe(shareReplay({ bufferSize: 1, refCount: false }));
        }
        return this.catalog$;
      }),
    );
  }

  product(productId: string): Observable<StoreProduct | null> {
    return this.products().pipe(map((items) => items.find((item) => item.id === productId) ?? null));
  }

  /** Forget the cached catalog (e.g. after sign-in changes the price tier). */
  invalidate(): void {
    this.catalog$ = undefined;
  }
}

function images(sku: string, imageUrl: string, gallery: readonly string[] | undefined): string[] {
  const all = [imageUrl, ...(gallery ?? [])].filter((url): url is string => !!url && !!url.trim());
  const unique = [...new Set(all)];
  return unique.length ? unique : [productImageUrl(sku)];
}

function fromPublicItem(item: PublicProduct): StoreProduct {
  return {
    id: item.id,
    sku: item.sku,
    name: item.name,
    description: item.description,
    price: item.listUnitPrice,
    listPrice: item.listUnitPrice,
    tierPrice: false,
    minOrderQty: Math.max(item.minOrderQty, 1),
    supportsPrivateLabel: item.supportsPrivateLabel,
    supportsExport: item.supportsExport,
    categoryKey: productCategoryKey(item.sku),
    packSize: item.packSize,
    uom: item.salesUomCode,
    images: images(item.sku, item.imageUrl, item.galleryImageUrls),
    foodLabel: item.foodLabel ?? null,
  };
}

function fromBuyerItem(item: ProductCatalogItem): StoreProduct {
  return {
    id: item.id,
    sku: item.sku,
    name: item.name,
    description: item.description,
    price: item.effectiveUnitPrice,
    listPrice: item.listUnitPrice,
    tierPrice: true,
    minOrderQty: Math.max(item.minOrderQty, 1),
    supportsPrivateLabel: item.supportsPrivateLabel,
    supportsExport: item.supportsExport,
    categoryKey: productCategoryKey(item.sku),
    packSize: item.packSize ?? "",
    uom: item.salesUomCode ?? "",
    images: images(item.sku, item.imageUrl ?? "", item.galleryImageUrls),
    foodLabel: item.foodLabel ?? null,
  };
}
