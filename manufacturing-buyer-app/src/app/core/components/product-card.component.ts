import { ChangeDetectionStrategy, Component, inject, input, signal } from "@angular/core";
import { RouterLink } from "@angular/router";
import { MatIconModule } from "@angular/material/icon";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { StoreProduct } from "../services/storefront.service";
import { CartService } from "../services/cart.service";

import { useFallbackImage } from "../utils/product-media.util";
@Component({
  selector: "app-product-card",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, MatIconModule, HisHopeTranslatePipe],
  template: `
    @let item = product();
    <article class="card" [attr.data-testid]="'product-card-' + item.sku">
      <a class="card__media" [routerLink]="['/catalog', item.id]" [attr.aria-label]="item.name">
        <img [src]="item.images[0]" [alt]="item.name" loading="lazy" (error)="fallback($event, item.sku)" />
        <span class="card__badges">
          @if (item.supportsExport) { <span class="badge">{{ 'buyer.store.badge.export' | hhTranslate }}</span> }
          @if (item.supportsPrivateLabel) { <span class="badge badge--muted">{{ 'buyer.store.badge.oem' | hhTranslate }}</span> }
        </span>
      </a>
      <div class="card__body">
        <span class="card__category">{{ item.categoryKey | hhTranslate }}</span>
        <a class="card__name" [routerLink]="['/catalog', item.id]">{{ item.name }}</a>
        @if (item.packSize) { <span class="card__meta">{{ item.packSize }}</span> }
        <div class="card__price">
          <strong>{{ i18n.formatCurrency(item.price, 'VND') }}</strong>
          @if (item.tierPrice && item.listPrice > item.price) {
            <s>{{ i18n.formatCurrency(item.listPrice, 'VND') }}</s>
          }
        </div>
        <span class="card__hint">
          @if (item.tierPrice) {
            {{ 'buyer.store.yourPrice' | hhTranslate }}
          } @else {
            {{ 'buyer.store.wholesaleHint' | hhTranslate }}
          }
        </span>
        <button type="button" class="card__add" [class.card__add--done]="added()" (click)="add(item)" [disabled]="busy()">
          <mat-icon>{{ added() ? 'check' : 'add_shopping_cart' }}</mat-icon>
          <span>{{ (added() ? 'buyer.store.added' : 'buyer.catalog.addToCart') | hhTranslate }}</span>
        </button>
        @if (item.minOrderQty > 1) {
          <span class="card__moq">{{ 'buyer.store.moq' | hhTranslate }}: {{ item.minOrderQty }}</span>
        }
      </div>
    </article>
  `,
  styles: [`
    :host { display: block; }
    .card { display: flex; flex-direction: column; height: 100%; background: var(--surface-white); border: 1px solid var(--border-default); border-radius: var(--radius-card); overflow: hidden; transition: box-shadow var(--motion-base) var(--ease-standard), transform var(--motion-base) var(--ease-standard); }
    .card:hover { box-shadow: 0 12px 32px color-mix(in srgb, var(--text-primary) 12%, transparent); transform: translateY(-2px); }
    .card__media { position: relative; display: block; aspect-ratio: 1 / 1; background: var(--surface-muted); overflow: hidden; }
    .card__media img { width: 100%; height: 100%; object-fit: cover; display: block; transition: transform 400ms var(--ease-standard); }
    .card:hover .card__media img { transform: scale(1.04); }
    .card__badges { position: absolute; top: 10px; left: 10px; display: flex; flex-wrap: wrap; gap: 6px; }
    .badge { padding: 2px 8px; border-radius: 999px; background: var(--color-primary); color: var(--color-on-primary); font-size: 11px; font-weight: var(--font-weight-bold); letter-spacing: .02em; }
    .badge--muted { background: color-mix(in srgb, var(--surface-white) 90%, transparent); color: var(--text-primary); }
    .card__body { display: flex; flex-direction: column; gap: 4px; padding: 14px 16px 16px; flex: 1; }
    .card__category { color: var(--text-secondary); font-size: var(--font-size-caption); text-transform: uppercase; letter-spacing: .06em; }
    .card__name { color: var(--text-primary); font-weight: var(--font-weight-bold); font-size: var(--font-size-body-emphasis); line-height: 1.35; }
    .card__name:hover { color: var(--color-primary); }
    .card__meta, .card__hint, .card__moq { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .card__price { display: flex; align-items: baseline; gap: 8px; margin-top: 6px; }
    .card__price strong { color: var(--color-primary); font-size: 1.15rem; }
    .card__price s { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .card__add { margin-top: auto; display: inline-flex; align-items: center; justify-content: center; gap: 6px; min-height: 40px; margin-block-start: 12px; border: 1px solid var(--color-primary); border-radius: var(--radius-button); background: transparent; color: var(--color-primary); font: inherit; font-weight: var(--font-weight-semibold); cursor: pointer; transition: background var(--motion-base), color var(--motion-base); }
    .card__add:hover, .card__add--done { background: var(--color-primary); color: var(--color-on-primary); }
    .card__add mat-icon { font-size: 18px; width: 18px; height: 18px; }
  `],
})
export class ProductCardComponent {
  readonly product = input.required<StoreProduct>();
  readonly i18n = inject(HisHopeI18nService);
  private readonly cart = inject(CartService);
  readonly added = signal(false);
  readonly busy = signal(false);

  readonly fallback = useFallbackImage;

  add(product: StoreProduct): void {
    this.busy.set(true);
    this.cart.add(product.id, product.minOrderQty).subscribe({
      next: () => {
        this.busy.set(false);
        this.added.set(true);
        setTimeout(() => this.added.set(false), 1800);
      },
      error: () => this.busy.set(false),
    });
  }
}
