import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Router, RouterLink } from "@angular/router";
import { Title } from "@angular/platform-browser";
import { forkJoin } from "rxjs";
import { MatIconModule } from "@angular/material/icon";
import {
  HisHopeApiErrorMessageService,
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { AuthService } from "../../core/services/auth.service";
import { CartService } from "../../core/services/cart.service";
import { BuyerCompanyAddress, CommerceApiService } from "../../core/services/commerce-api.service";
import { StoreProduct, StorefrontService } from "../../core/services/storefront.service";

interface CartRow {
  product: StoreProduct;
  quantity: number;
}

import { useFallbackImage } from "../../core/utils/product-media.util";
import { newIdempotencyKey } from "../../core/utils/idempotency-key.util";
import { FormsModule } from "@angular/forms";
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, MatIconModule, HisHopeTranslatePipe, FormsModule],
  template: `
    <section class="cart" data-testid="buyer-cart">
      <div class="fx-container">
        <h1>{{ 'buyer.cart.title' | hhTranslate }}</h1>

        @if (loading()) {
          <div class="state">{{ 'buyer.cart.loading' | hhTranslate }}</div>
        } @else if (!rows().length) {
          <div class="state">
            <mat-icon>shopping_bag</mat-icon>
            <p>{{ 'buyer.cart.empty' | hhTranslate }}</p>
            <a class="fx-btn-primary" routerLink="/catalog">{{ 'buyer.store.continueShopping' | hhTranslate }}</a>
          </div>
        } @else {
          <div class="cart__layout">
            <ul class="lines">
              @for (row of rows(); track row.product.id) {
                <li class="line">
                  <a class="line__media" [routerLink]="['/catalog', row.product.id]">
                    <img [src]="row.product.images[0]" [alt]="row.product.name" loading="lazy" (error)="fallback($event, row.product.sku)" />
                  </a>
                  <div class="line__info">
                    <a class="line__name" [routerLink]="['/catalog', row.product.id]">{{ row.product.name }}</a>
                    <span class="line__meta">{{ row.product.sku }}@if (row.product.packSize) { · {{ row.product.packSize }} }</span>
                    <span class="line__unit">{{ i18n.formatCurrency(row.product.price, 'VND') }}</span>
                    <div class="line__actions">
                      <div class="qty" role="group" [attr.aria-label]="'buyer.store.quantity' | hhTranslate">
                        <button type="button" (click)="setQuantity(row, row.quantity - 1)" [disabled]="busy() || row.quantity <= row.product.minOrderQty" [attr.aria-label]="'buyer.store.decrease' | hhTranslate"><mat-icon>remove</mat-icon></button>
                        <span aria-live="polite">{{ row.quantity }}</span>
                        <button type="button" (click)="setQuantity(row, row.quantity + 1)" [disabled]="busy()" [attr.aria-label]="'buyer.store.increase' | hhTranslate"><mat-icon>add</mat-icon></button>
                      </div>
                      <button type="button" class="line__remove" (click)="remove(row)" [disabled]="busy()">
                        <mat-icon>delete_outline</mat-icon>{{ 'buyer.store.remove' | hhTranslate }}
                      </button>
                    </div>
                  </div>
                  <strong class="line__total">{{ i18n.formatCurrency(row.product.price * row.quantity, 'VND') }}</strong>
                </li>
              }
            </ul>

            <aside class="summary">
              <h2>{{ 'buyer.store.orderSummary' | hhTranslate }}</h2>
              <div class="summary__row"><span>{{ 'buyer.store.subtotal' | hhTranslate }} ({{ itemCount() }})</span><span>{{ i18n.formatCurrency(subtotal(), 'VND') }}</span></div>
              <div class="summary__row summary__muted"><span>{{ 'buyer.store.shipping' | hhTranslate }}</span><span>{{ 'buyer.store.shippingLater' | hhTranslate }}</span></div>
              <div class="summary__row summary__total"><span>{{ 'buyer.total' | hhTranslate }}</span><strong>{{ i18n.formatCurrency(subtotal(), 'VND') }}</strong></div>
              @if (error()) {
                <p class="summary__error" role="alert">{{ error() }}</p>
              }
              @if (signedIn()) {
                <div class="summary__purchase">
                  <label>{{ 'buyer.checkout.poNumber' | hhTranslate }}
                    <input [(ngModel)]="poNumber" name="poNumber" maxlength="100" />
                  </label>
                  @if (companyAddresses().length) {
                    <label>{{ 'buyer.checkout.shippingAddress' | hhTranslate }}
                      <select [(ngModel)]="shippingAddressId" name="shippingAddressId">
                        @for (a of companyAddresses(); track a.id) {
                          <option [value]="a.id">{{ a.label ? a.label + ' — ' : '' }}{{ a.line }}{{ a.province ? ', ' + a.province : '' }}</option>
                        }
                        <option value="">{{ 'buyer.checkout.otherAddress' | hhTranslate }}</option>
                      </select>
                    </label>
                  }
                  @if (!shippingAddressId) {
                    <label>{{ 'buyer.checkout.deliveryAddress' | hhTranslate }}
                      <textarea [(ngModel)]="deliveryAddress" name="deliveryAddress" rows="2" maxlength="500"></textarea>
                    </label>
                  }
                  <label>{{ 'buyer.checkout.note' | hhTranslate }}
                    <textarea [(ngModel)]="note" name="note" rows="2" maxlength="1000"></textarea>
                  </label>
                </div>
                <button type="button" class="fx-btn-primary summary__cta" [disabled]="busy()" (click)="checkout()">
                  {{ (busy() ? 'buyer.processing' : 'buyer.checkout') | hhTranslate }}
                </button>
              } @else {
                <button type="button" class="fx-btn-primary summary__cta" (click)="signIn()">
                  <mat-icon>lock</mat-icon>{{ 'buyer.store.signInToCheckout' | hhTranslate }}
                </button>
                <p class="summary__hint">{{ 'buyer.store.signInCheckoutHint' | hhTranslate }}</p>
              }
              <a class="summary__continue" routerLink="/catalog">← {{ 'buyer.store.continueShopping' | hhTranslate }}</a>
            </aside>
          </div>
        }
      </div>
    </section>
  `,
  styles: [`
    .cart { padding: 28px 0 64px; }
    h1 { margin: 0 0 24px; font-size: clamp(1.6rem, 3vw, 2.2rem); color: var(--text-primary); }
    .cart__layout { display: grid; grid-template-columns: minmax(0, 1fr) 340px; gap: 32px; align-items: start; }
    .lines { margin: 0; padding: 0; list-style: none; border-top: 1px solid var(--border-default); }
    .line { display: grid; grid-template-columns: 96px minmax(0, 1fr) auto; gap: 16px; padding: 20px 0; border-bottom: 1px solid var(--border-default); }
    .line__media { width: 96px; height: 96px; border-radius: 12px; overflow: hidden; background: var(--surface-muted); }
    .line__media img { width: 100%; height: 100%; object-fit: cover; }
    .line__info { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
    .line__name { color: var(--text-primary); font-weight: var(--font-weight-bold); }
    .line__name:hover { color: var(--color-primary); }
    .line__meta, .line__unit { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .line__actions { display: flex; flex-wrap: wrap; align-items: center; gap: 16px; margin-top: 10px; }
    .qty { display: inline-flex; align-items: center; border: 1px solid var(--border-default); border-radius: var(--radius-button); }
    .qty button { display: grid; place-items: center; width: 34px; height: 34px; border: 0; background: none; color: var(--text-primary); cursor: pointer; }
    .qty button:disabled { opacity: .4; cursor: default; }
    .qty mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .qty span { min-width: 36px; text-align: center; font-weight: var(--font-weight-semibold); }
    .line__remove { display: inline-flex; align-items: center; gap: 4px; border: 0; background: none; color: var(--text-secondary); font: inherit; font-size: var(--font-size-caption); cursor: pointer; }
    .line__remove:hover { color: var(--color-error, #b3261e); }
    .line__remove mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .line__total { color: var(--text-primary); white-space: nowrap; }
    .summary { position: sticky; top: 150px; display: flex; flex-direction: column; gap: 12px; padding: 24px; border: 1px solid var(--border-default); border-radius: var(--radius-card); background: var(--surface-white); }
    .summary h2 { margin: 0 0 4px; font-size: 1.15rem; }
    .summary__row { display: flex; justify-content: space-between; gap: 12px; }
    .summary__muted { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .summary__total { padding-top: 12px; border-top: 1px solid var(--border-default); font-size: 1.1rem; }
    .summary__total strong { color: var(--color-primary); }
    .summary__cta { width: 100%; min-height: 50px; margin-top: 4px; }
    .summary__hint { margin: 0; color: var(--text-secondary); font-size: var(--font-size-caption); text-align: center; }
    .summary__purchase { display: grid; gap: var(--space-sm, 0.5rem); font-size: var(--font-size-caption); }
    .summary__purchase label { display: grid; gap: var(--space-xs, 0.25rem); }
    .summary__purchase input, .summary__purchase textarea { font: inherit; padding: var(--space-xs, 0.25rem) var(--space-sm, 0.5rem); border: 1px solid var(--border-default); border-radius: var(--radius-control, 0.5rem); }
    .summary__error { margin: 0; color: var(--color-error, #b3261e); font-size: var(--font-size-caption); }
    .summary__continue { color: var(--color-primary); font-size: var(--font-size-caption); font-weight: var(--font-weight-semibold); text-align: center; }
    .state { display: flex; flex-direction: column; align-items: center; gap: 16px; padding: 64px 16px; text-align: center; color: var(--text-secondary); }
    .state mat-icon { font-size: 48px; width: 48px; height: 48px; }
    @media (max-width: 860px) {
      .cart__layout { grid-template-columns: 1fr; }
      .summary { position: static; }
      .line { grid-template-columns: 72px minmax(0, 1fr); }
      .line__media { width: 72px; height: 72px; }
      .line__total { grid-column: 2; }
    }
  `],
})
export class CartPageComponent implements OnInit {
  private readonly cart = inject(CartService);
  private readonly storefront = inject(StorefrontService);
  private readonly api = inject(CommerceApiService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly title = inject(Title);
  readonly i18n = inject(HisHopeI18nService);

  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal("");
  readonly signedIn = signal(false);
  private readonly catalog = signal<Map<string, StoreProduct>>(new Map());

  readonly rows = computed<CartRow[]>(() =>
    this.cart
      .lines()
      .map((line) => ({ product: this.catalog().get(line.productId), quantity: line.quantity }))
      .filter((row): row is CartRow => !!row.product),
  );
  readonly itemCount = computed(() => this.rows().reduce((sum, row) => sum + row.quantity, 0));
  readonly subtotal = computed(() => this.rows().reduce((sum, row) => sum + row.product.price * row.quantity, 0));

  ngOnInit(): void {
    this.title.setTitle(`${this.i18n.t("buyer.cart.title")} | Nacoms`);
    forkJoin({
      signedIn: this.storefront.signedIn(),
      lines: this.cart.load(),
      products: this.storefront.products(),
    })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ signedIn, products }) => {
          this.signedIn.set(signedIn);
          if (signedIn) this.prefillDeliveryAddress();
          this.catalog.set(new Map(products.map((product) => [product.id, product])));
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(this.errors.message(error, "buyer.cart.error"));
          this.loading.set(false);
        },
      });
  }

  readonly fallback = useFallbackImage;

  setQuantity(row: CartRow, quantity: number): void {
    this.run(this.cart.setQuantity(row.product.id, Math.max(quantity, row.product.minOrderQty)));
  }

  remove(row: CartRow): void {
    this.run(this.cart.remove(row.product.id));
  }

  signIn(): void {
    this.auth.login("/cart");
  }

  poNumber = "";
  deliveryAddress = "";
  note = "";

  /** Shipping addresses of the company being bought for (empty for a personal purchase). */
  readonly companyAddresses = signal<BuyerCompanyAddress[]>([]);
  shippingAddressId = "";

  /** Company purchase: offer its address book. Personal purchase: offer the registered company address. */
  private prefillDeliveryAddress(): void {
    this.api.getCompanyContext().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (context) => {
        const shipping = (context.addresses ?? []).filter((a) => a.kind === "shipping");
        this.companyAddresses.set(shipping);
        this.shippingAddressId = (shipping.find((a) => a.isDefault) ?? shipping[0])?.id ?? "";
      },
    });
    this.api.getProfile().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (profile) => {
        if (!this.deliveryAddress && profile.companyAddress) this.deliveryAddress = profile.companyAddress;
      },
    });
  }

  /** Reused across retries of one checkout so a lost response cannot place a second order. */
  private checkoutKey = newIdempotencyKey();

  checkout(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set("");
    const details = this.shippingAddressId
      ? { poNumber: this.poNumber.trim(), note: this.note.trim(), shippingAddressId: this.shippingAddressId }
      : { poNumber: this.poNumber.trim(), deliveryAddress: this.deliveryAddress.trim(), note: this.note.trim() };
    this.api.checkout(this.checkoutKey, details).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (order) => {
        this.checkoutKey = newIdempotencyKey();
        this.cart.reset();
        void this.router.navigate(["/orders", order.id]);
      },
      error: (error) => {
        this.error.set(this.errors.message(error, "buyer.checkout.error"));
        this.busy.set(false);
      },
    });
  }

  private run(action: ReturnType<CartService["add"]>): void {
    this.busy.set(true);
    action.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.busy.set(false),
      error: (error) => {
        this.error.set(this.errors.message(error, "buyer.cart.error"));
        this.busy.set(false);
      },
    });
  }
}
