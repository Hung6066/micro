import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  signal,
} from "@angular/core";
import { DOCUMENT } from "@angular/common";
import { ActivatedRoute, Router, RouterLink } from "@angular/router";
import { Meta, Title } from "@angular/platform-browser";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { combineLatest, map } from "rxjs";
import { MatIconModule } from "@angular/material/icon";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ProductCardComponent } from "../../core/components/product-card.component";
import { AuthService } from "../../core/services/auth.service";
import { CartService } from "../../core/services/cart.service";
import { StoreProduct, StorefrontService } from "../../core/services/storefront.service";

const JSON_LD_ID = "product-jsonld";

import { useFallbackImage } from "../../core/utils/product-media.util";
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, MatIconModule, HisHopeTranslatePipe, ProductCardComponent],
  template: `
    <section class="pdp" data-testid="buyer-product-detail">
      <div class="fx-container">
        <nav class="breadcrumb" [attr.aria-label]="'buyer.store.breadcrumb' | hhTranslate">
          <a routerLink="/home">{{ 'buyer.nav.home' | hhTranslate }}</a>
          <mat-icon>chevron_right</mat-icon>
          <a routerLink="/catalog">{{ 'buyer.nav.catalog' | hhTranslate }}</a>
          @if (product(); as item) {
            <mat-icon>chevron_right</mat-icon>
            <a routerLink="/catalog" [queryParams]="{ cat: item.categoryKey }">{{ item.categoryKey | hhTranslate }}</a>
            <mat-icon>chevron_right</mat-icon>
            <span aria-current="page">{{ item.name }}</span>
          }
        </nav>

        @if (loading()) {
          <div class="pdp__grid">
            <div class="skeleton skeleton--media"></div>
            <div class="skeleton skeleton--text"></div>
          </div>
        } @else if (product(); as item) {
          <div class="pdp__grid">
            <div class="gallery">
              <div class="gallery__main">
                <img [src]="item.images[activeImage()]" [alt]="item.name" (error)="fallback($event, item.sku)" />
              </div>
              @if (item.images.length > 1) {
                <div class="gallery__thumbs">
                  @for (image of item.images; track image; let i = $index) {
                    <button type="button" [attr.aria-pressed]="i === activeImage()" [class.active]="i === activeImage()" (click)="activeImage.set(i)">
                      <img [src]="image" [alt]="item.name + ' ' + (i + 1)" loading="lazy" (error)="fallback($event, item.sku)" />
                    </button>
                  }
                </div>
              }
            </div>

            <div class="info">
              <span class="info__category">{{ item.categoryKey | hhTranslate }}</span>
              <h1>{{ item.name }}</h1>
              <p class="info__sku">
                {{ 'buyer.catalog.sku' | hhTranslate }}: {{ item.sku }}
                @if (item.packSize) {
                  · {{ item.packSize }}
                }
              </p>

              <div class="price">
                <strong>{{ i18n.formatCurrency(item.price, 'VND') }}</strong>
                @if (item.tierPrice && item.listPrice > item.price) {
                  <s>{{ i18n.formatCurrency(item.listPrice, 'VND') }}</s>
                  <span class="price__save">-{{ savePercent(item) }}%</span>
                }
              </div>
              <p class="price__note">
                @if (item.tierPrice) {
                  {{ 'buyer.store.yourPrice' | hhTranslate }}
                } @else {
                  {{ 'buyer.store.retailNote' | hhTranslate }}
                  <button type="button" class="link" (click)="signIn()">{{ 'buyer.store.signInForWholesale' | hhTranslate }}</button>
                }
              </p>

              @if (item.description) {
                <p class="info__desc">{{ item.description }}</p>
              }

              <div class="buy">
                <div class="qty" role="group" [attr.aria-label]="'buyer.store.quantity' | hhTranslate">
                  <button type="button" (click)="changeQty(-1, item)" [disabled]="quantity() <= item.minOrderQty" [attr.aria-label]="'buyer.store.decrease' | hhTranslate">
                    <mat-icon>remove</mat-icon>
                  </button>
                  <input type="number" [min]="item.minOrderQty" [value]="quantity()" (change)="setQty($any($event.target).valueAsNumber, item)" [attr.aria-label]="'buyer.store.quantity' | hhTranslate" />
                  <button type="button" (click)="changeQty(1, item)" [attr.aria-label]="'buyer.store.increase' | hhTranslate">
                    <mat-icon>add</mat-icon>
                  </button>
                </div>
                <button type="button" class="fx-btn-outline buy__add" [disabled]="busy()" (click)="addToCart(item, false)">
                  <mat-icon>{{ added() ? 'check' : 'add_shopping_cart' }}</mat-icon>
                  {{ (added() ? 'buyer.store.added' : 'buyer.catalog.addToCart') | hhTranslate }}
                </button>
                <button type="button" class="fx-btn-primary buy__now" [disabled]="busy()" (click)="addToCart(item, true)">
                  {{ 'buyer.store.buyNow' | hhTranslate }}
                </button>
              </div>
              @if (item.minOrderQty > 1) {
                <p class="info__moq"><mat-icon>info</mat-icon>{{ 'buyer.store.moq' | hhTranslate }}: {{ item.minOrderQty }}</p>
              }

              <ul class="assurance">
                <li><mat-icon>verified</mat-icon><span>{{ 'buyer.store.assurance.quality' | hhTranslate }}</span></li>
                <li><mat-icon>local_shipping</mat-icon><span>{{ 'buyer.store.assurance.tracking' | hhTranslate }}</span></li>
                <li><mat-icon>support_agent</mat-icon><span>{{ 'buyer.store.assurance.support' | hhTranslate }}</span></li>
              </ul>

              <a class="rfq-link" routerLink="/rfq">
                <mat-icon>request_quote</mat-icon>
                <span><strong>{{ 'buyer.store.wholesaleTitle' | hhTranslate }}</strong> {{ 'buyer.store.wholesaleBody' | hhTranslate }}</span>
                <mat-icon>chevron_right</mat-icon>
              </a>
            </div>
          </div>

          <section class="specs">
            <h2>{{ 'buyer.store.specs' | hhTranslate }}</h2>
            <dl>
              <div><dt>{{ 'buyer.catalog.sku' | hhTranslate }}</dt><dd>{{ item.sku }}</dd></div>
              <div><dt>{{ 'buyer.store.category' | hhTranslate }}</dt><dd>{{ item.categoryKey | hhTranslate }}</dd></div>
              @if (item.packSize) {
                <div><dt>{{ 'buyer.store.packSize' | hhTranslate }}</dt><dd>{{ item.packSize }}</dd></div>
              }
              @if (item.uom) {
                <div><dt>{{ 'buyer.store.unit' | hhTranslate }}</dt><dd>{{ item.uom }}</dd></div>
              }
              <div><dt>{{ 'buyer.catalog.minOrder' | hhTranslate }}</dt><dd>{{ item.minOrderQty }}</dd></div>
              <div><dt>{{ 'buyer.catalog.privateLabel' | hhTranslate }}</dt><dd>{{ (item.supportsPrivateLabel ? 'buyer.catalog.yes' : 'buyer.catalog.no') | hhTranslate }}</dd></div>
              <div><dt>{{ 'buyer.catalog.export' | hhTranslate }}</dt><dd>{{ (item.supportsExport ? 'buyer.catalog.yes' : 'buyer.catalog.no') | hhTranslate }}</dd></div>
            </dl>
          </section>

          <section class="specs food-label" data-testid="food-label">
            <h2>{{ 'buyer.label.title' | hhTranslate }}</h2>
            @if (item.foodLabel; as label) {
              <dl>
                @for (field of labelFields; track field) {
                  @if (label[field]) { <div><dt>{{ 'buyer.label.' + field | hhTranslate }}</dt><dd>{{ label[field] }}</dd></div> }
                }
              </dl>
            } @else {
              <p class="food-label__missing">{{ 'buyer.label.missing' | hhTranslate }}</p>
            }
          </section>

          @if (related().length) {
            <section class="related">
              <h2>{{ 'buyer.store.related' | hhTranslate }}</h2>
              <div class="related__grid">
                @for (other of related(); track other.id) {
                  <app-product-card [product]="other" />
                }
              </div>
            </section>
          }
        } @else {
          <div class="state">
            <mat-icon>inventory_2</mat-icon>
            <h1>{{ 'buyer.store.notFound' | hhTranslate }}</h1>
            <a class="fx-btn-primary" routerLink="/catalog">{{ 'buyer.catalog.back' | hhTranslate }}</a>
          </div>
        }
      </div>
    </section>
  `,
  styles: [`
    .pdp { padding: 20px 0 64px; }
    .breadcrumb { display: flex; flex-wrap: wrap; align-items: center; gap: 4px; margin-bottom: 20px; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .breadcrumb a:hover { color: var(--color-primary); }
    .breadcrumb mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .pdp__grid { display: grid; grid-template-columns: minmax(0, 1.05fr) minmax(0, 1fr); gap: 48px; align-items: start; }
    .gallery { position: sticky; top: 150px; display: flex; flex-direction: column; gap: 12px; }
    .gallery__main { aspect-ratio: 1 / 1; border-radius: var(--radius-card); overflow: hidden; background: var(--surface-muted); }
    .gallery__main img { width: 100%; height: 100%; object-fit: cover; display: block; }
    .gallery__thumbs { display: flex; gap: 10px; overflow-x: auto; }
    .gallery__thumbs button { flex: none; width: 76px; height: 76px; padding: 0; border: 2px solid transparent; border-radius: 10px; overflow: hidden; background: none; cursor: pointer; }
    .gallery__thumbs button.active { border-color: var(--color-primary); }
    .gallery__thumbs img { width: 100%; height: 100%; object-fit: cover; }
    .info__category { color: var(--color-primary); font-size: var(--font-size-caption); font-weight: var(--font-weight-bold); text-transform: uppercase; letter-spacing: .08em; }
    h1 { margin: 6px 0 4px; color: var(--text-primary); font-size: clamp(1.6rem, 3vw, 2.25rem); line-height: 1.2; }
    .info__sku { margin: 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .price { display: flex; align-items: baseline; flex-wrap: wrap; gap: 12px; margin-top: 20px; }
    .price strong { color: var(--color-primary); font-size: 2rem; }
    .price s { color: var(--text-secondary); }
    .price__save { padding: 2px 8px; border-radius: 999px; background: color-mix(in srgb, var(--color-primary) 12%, transparent); color: var(--color-primary); font-weight: var(--font-weight-bold); font-size: var(--font-size-caption); }
    .price__note { margin: 4px 0 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .link { padding: 0; border: 0; background: none; color: var(--color-primary); font: inherit; font-weight: var(--font-weight-semibold); text-decoration: underline; cursor: pointer; }
    .info__desc { margin: 20px 0 0; color: var(--text-primary); line-height: var(--leading-body); }
    .buy { display: flex; flex-wrap: wrap; gap: 12px; margin-top: 28px; }
    .qty { display: inline-flex; align-items: center; border: 1px solid var(--border-default); border-radius: var(--radius-button); overflow: hidden; }
    .qty button { display: grid; place-items: center; width: 44px; height: 46px; border: 0; background: var(--surface-white); color: var(--text-primary); cursor: pointer; }
    .qty button:disabled { opacity: .4; cursor: default; }
    .qty input { width: 64px; height: 46px; border: 0; border-inline: 1px solid var(--border-default); background: var(--surface-white); color: var(--text-primary); text-align: center; font: inherit; -moz-appearance: textfield; appearance: textfield; }
    .qty input::-webkit-inner-spin-button, .qty input::-webkit-outer-spin-button { -webkit-appearance: none; margin: 0; }
    .buy__add, .buy__now { flex: 1 1 160px; min-height: 48px; }
    .info__moq { display: flex; align-items: center; gap: 6px; margin: 10px 0 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .info__moq mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .assurance { display: grid; gap: 10px; margin: 28px 0 0; padding: 18px 0 0; list-style: none; border-top: 1px solid var(--border-default); }
    .assurance li { display: flex; align-items: center; gap: 10px; color: var(--text-primary); }
    .assurance mat-icon { color: var(--color-primary); }
    .rfq-link { display: flex; align-items: center; gap: 12px; margin-top: 20px; padding: 14px 16px; border-radius: var(--radius-card); background: color-mix(in srgb, var(--color-primary) 8%, var(--surface-white)); color: var(--text-secondary); font-size: var(--font-size-caption); }
    .rfq-link strong { color: var(--text-primary); }
    .rfq-link mat-icon { flex: none; color: var(--color-primary); }
    .specs, .related { margin-top: 56px; }
    .food-label dd { white-space: pre-line; text-align: right; }
    .food-label__missing { color: var(--text-secondary); }
    .specs h2, .related h2 { margin: 0 0 16px; font-size: 1.35rem; color: var(--text-primary); }
    .specs dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 0 32px; margin: 0; }
    .specs dl div { display: flex; justify-content: space-between; gap: 16px; padding: 12px 0; border-bottom: 1px solid var(--border-default); }
    dt { color: var(--text-secondary); }
    dd { margin: 0; color: var(--text-primary); font-weight: var(--font-weight-semibold); text-align: right; }
    .related__grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 20px; }
    .state { display: flex; flex-direction: column; align-items: center; gap: 16px; padding: 64px 16px; text-align: center; color: var(--text-secondary); }
    .state mat-icon { font-size: 44px; width: 44px; height: 44px; }
    .skeleton { border-radius: var(--radius-card); background: var(--surface-muted); }
    .skeleton--media { aspect-ratio: 1 / 1; }
    .skeleton--text { height: 360px; }
    @media (max-width: 860px) {
      .pdp__grid { grid-template-columns: 1fr; gap: 24px; }
      .gallery { position: static; }
      .related__grid { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; }
    }
  `],
})
export class ProductDetailPageComponent implements OnInit {
  /** Label fields in the order a pre-packaged food label lists them. */
  readonly labelFields = ["netContent", "ingredients", "allergens", "usage", "storage", "shelfLife", "origin", "manufacturer", "foodSafetyDeclaration"] as const;

  private readonly storefront = inject(StorefrontService);
  private readonly cart = inject(CartService);
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);
  private readonly document = inject(DOCUMENT);
  readonly i18n = inject(HisHopeI18nService);

  readonly product = signal<StoreProduct | null>(null);
  readonly all = signal<StoreProduct[]>([]);
  readonly loading = signal(true);
  readonly quantity = signal(1);
  readonly activeImage = signal(0);
  readonly busy = signal(false);
  readonly added = signal(false);

  readonly related = computed(() => {
    const current = this.product();
    if (!current) return [];
    const others = this.all().filter((item) => item.id !== current.id);
    return [
      ...others.filter((item) => item.categoryKey === current.categoryKey),
      ...others.filter((item) => item.categoryKey !== current.categoryKey),
    ].slice(0, 4);
  });

  ngOnInit(): void {
    combineLatest([this.route.paramMap, this.storefront.products()])
      .pipe(
        map(([params, items]) => ({ id: params.get("productId") ?? "", items })),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({
        next: ({ id, items }) => {
          const item = items.find((candidate) => candidate.id === id) ?? null;
          this.all.set(items);
          this.product.set(item);
          this.activeImage.set(0);
          this.quantity.set(item?.minOrderQty ?? 1);
          this.loading.set(false);
          this.publishSeo(item);
        },
        error: () => this.loading.set(false),
      });
    this.destroyRef.onDestroy(() => this.document.getElementById(JSON_LD_ID)?.remove());
  }

  readonly fallback = useFallbackImage;

  savePercent(item: StoreProduct): number {
    return Math.round((1 - item.price / item.listPrice) * 100);
  }

  changeQty(delta: number, item: StoreProduct): void {
    this.setQty(this.quantity() + delta, item);
  }

  setQty(value: number, item: StoreProduct): void {
    this.quantity.set(Number.isFinite(value) ? Math.max(item.minOrderQty, Math.floor(value)) : item.minOrderQty);
  }

  addToCart(item: StoreProduct, checkout: boolean): void {
    this.busy.set(true);
    this.cart.add(item.id, this.quantity()).subscribe({
      next: () => {
        this.busy.set(false);
        if (checkout) {
          void this.router.navigateByUrl("/cart");
          return;
        }
        this.added.set(true);
        setTimeout(() => this.added.set(false), 1800);
      },
      error: () => this.busy.set(false),
    });
  }

  signIn(): void {
    this.auth.login(this.router.url);
  }

  private publishSeo(item: StoreProduct | null): void {
    this.document.getElementById(JSON_LD_ID)?.remove();
    if (!item) return;
    const description = item.description || item.name;
    this.title.setTitle(`${item.name} | Nacoms`);
    this.meta.updateTag({ name: "description", content: description.slice(0, 160) });
    this.meta.updateTag({ property: "og:title", content: item.name });
    this.meta.updateTag({ property: "og:description", content: description.slice(0, 200) });
    this.meta.updateTag({ property: "og:image", content: item.images[0] });
    this.meta.updateTag({ property: "og:type", content: "product" });

    // Structured data for search engines: always the public retail price, never a buyer's tier price.
    const script = this.document.createElement("script");
    script.id = JSON_LD_ID;
    script.type = "application/ld+json";
    script.text = JSON.stringify({
      "@context": "https://schema.org",
      "@type": "Product",
      name: item.name,
      sku: item.sku,
      description,
      image: item.images,
      brand: { "@type": "Brand", name: "Nacoms" },
      offers: {
        "@type": "Offer",
        priceCurrency: "VND",
        price: item.listPrice,
        url: this.document.location?.href,
      },
    });
    this.document.head.appendChild(script);
  }
}
