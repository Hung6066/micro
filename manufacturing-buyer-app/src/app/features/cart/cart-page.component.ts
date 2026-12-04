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
import { BuyerCompanyAddress, CheckoutQuote, CommerceApiService } from "../../core/services/commerce-api.service";
import { LEGAL_TERMS_VERSION } from "../../core/legal/merchant";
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
              <h2>{{ (step() === 'review' ? 'buyer.checkout.reviewTitle' : 'buyer.store.orderSummary') | hhTranslate }}</h2>
              @if (step() === 'details') {
                <div class="summary__row"><span>{{ 'buyer.store.subtotal' | hhTranslate }} ({{ itemCount() }})</span><span>{{ i18n.formatCurrency(subtotal(), 'VND') }}</span></div>
                <div class="summary__row summary__muted">
                  <span>{{ 'buyer.store.shipping' | hhTranslate }}</span>
                  <span>{{ quote() ? i18n.formatCurrency(quote()!.shippingFee, 'VND') : ('buyer.checkout.chooseProvince' | hhTranslate) }}</span>
                </div>
                @if (quote()?.remainingForFreeShipping; as remaining) {
                  <p class="summary__hint">{{ 'buyer.checkout.freeShippingHint' | hhTranslate: 'Buy {{amount}} more for free shipping.' : { amount: i18n.formatCurrency(remaining, 'VND') } }}</p>
                }
                <div class="summary__row summary__total"><span>{{ 'buyer.checkout.amountToPay' | hhTranslate }}</span><strong>{{ i18n.formatCurrency(quote()?.total ?? subtotal(), 'VND') }}</strong></div>
              }
              @if (error()) {
                <p class="summary__error" role="alert">{{ error() }}</p>
              }
              @if (!signedIn()) {
                <button type="button" class="fx-btn-primary summary__cta" (click)="signIn()">
                  <mat-icon>lock</mat-icon>{{ 'buyer.store.signInToCheckout' | hhTranslate }}
                </button>
                <p class="summary__hint">{{ 'buyer.store.signInCheckoutHint' | hhTranslate }}</p>
              } @else if (step() === 'details') {
                <form class="summary__purchase" (ngSubmit)="review()" data-testid="checkout-details">
                  @if (companyAddresses().length) {
                    <label>{{ 'buyer.checkout.shippingAddress' | hhTranslate }}
                      <select [(ngModel)]="shippingAddressId" name="shippingAddressId" (ngModelChange)="requote()">
                        @for (a of companyAddresses(); track a.id) {
                          <option [value]="a.id">{{ a.label ? a.label + ' — ' : '' }}{{ a.line }}{{ a.ward ? ', ' + a.ward : '' }}{{ a.province ? ', ' + a.province : '' }}</option>
                        }
                        <option value="">{{ 'buyer.checkout.otherAddress' | hhTranslate }}</option>
                      </select>
                    </label>
                  }
                  @if (!shippingAddressId || needsProvince()) {
                    @if (!shippingAddressId) {
                      <label>{{ 'buyer.checkout.addressLine' | hhTranslate }}
                        <input [(ngModel)]="addressLine" name="addressLine" maxlength="300" required autocomplete="street-address" />
                      </label>
                      <label>{{ 'buyer.checkout.ward' | hhTranslate }}
                        <input [(ngModel)]="ward" name="ward" maxlength="100" required />
                      </label>
                    }
                    <label>{{ 'buyer.checkout.province' | hhTranslate }}
                      <select [(ngModel)]="province" name="province" required (ngModelChange)="requote()">
                        <option value="" disabled>{{ 'buyer.checkout.chooseProvince' | hhTranslate }}</option>
                        @for (p of provinces(); track p) { <option [value]="p">{{ p }}</option> }
                      </select>
                    </label>
                  }
                  <fieldset class="summary__payment">
                    <legend>{{ 'buyer.checkout.paymentMethod' | hhTranslate }}</legend>
                    @for (m of paymentMethods(); track m) {
                      <label class="summary__radio"><input type="radio" name="paymentMethod" [value]="m" [(ngModel)]="paymentMethod" required /> {{ 'buyer.checkout.payment.' + m | hhTranslate }}</label>
                    }
                  </fieldset>
                  <label>{{ 'buyer.checkout.poNumber' | hhTranslate }}
                    <input [(ngModel)]="poNumber" name="poNumber" maxlength="100" />
                  </label>
                  <label>{{ 'buyer.checkout.note' | hhTranslate }}
                    <textarea [(ngModel)]="note" name="note" rows="2" maxlength="1000"></textarea>
                  </label>
                  <button type="submit" class="fx-btn-primary summary__cta" [disabled]="busy() || !canReview()">
                    {{ 'buyer.checkout.continueToReview' | hhTranslate }}
                  </button>
                </form>
              } @else if (quote(); as q) {
                <div class="review" data-testid="checkout-review">
                  <table class="review__lines">
                    <thead><tr><th>{{ 'buyer.checkout.product' | hhTranslate }}</th><th>{{ 'buyer.store.quantity' | hhTranslate }}</th><th>{{ 'buyer.checkout.unitPrice' | hhTranslate }}</th><th>{{ 'buyer.checkout.lineTotal' | hhTranslate }}</th></tr></thead>
                    <tbody>
                      @for (l of q.lines; track l.productId) {
                        <tr><td>{{ l.name }}</td><td>{{ l.quantity }}{{ l.uom ? ' ' + l.uom : '' }}</td><td>{{ i18n.formatCurrency(l.unitPrice, 'VND') }}</td><td>{{ i18n.formatCurrency(l.lineTotal, 'VND') }}</td></tr>
                      }
                    </tbody>
                  </table>
                  <div class="summary__row"><span>{{ 'buyer.checkout.goodsTotal' | hhTranslate }}</span><span>{{ i18n.formatCurrency(q.goodsTotal, 'VND') }}</span></div>
                  <div class="summary__row summary__muted"><span>{{ 'buyer.checkout.vatIncluded' | hhTranslate }}</span><span>{{ i18n.formatCurrency(q.vatAmount, 'VND') }}</span></div>
                  <div class="summary__row"><span>{{ 'buyer.store.shipping' | hhTranslate }} ({{ q.province }})</span><span>{{ q.shippingFee ? i18n.formatCurrency(q.shippingFee, 'VND') : ('buyer.checkout.freeShipping' | hhTranslate) }}</span></div>
                  <div class="summary__row summary__total"><span>{{ 'buyer.checkout.amountToPay' | hhTranslate }}</span><strong>{{ i18n.formatCurrency(q.total, 'VND') }}</strong></div>
                  <dl class="review__details">
                    <dt>{{ 'buyer.checkout.deliverTo' | hhTranslate }}</dt><dd>{{ deliverySummary() }}</dd>
                    <dt>{{ 'buyer.checkout.paymentMethod' | hhTranslate }}</dt><dd>{{ 'buyer.checkout.payment.' + paymentMethod | hhTranslate }}</dd>
                    @if (poNumber.trim()) { <dt>{{ 'buyer.checkout.poNumber' | hhTranslate }}</dt><dd>{{ poNumber.trim() }}</dd> }
                    @if (note.trim()) { <dt>{{ 'buyer.checkout.note' | hhTranslate }}</dt><dd>{{ note.trim() }}</dd> }
                  </dl>
                  <button type="button" class="summary__edit" (click)="edit()">{{ 'buyer.checkout.edit' | hhTranslate }}</button>
                  <label class="review__terms">
                    <input type="checkbox" [(ngModel)]="acceptTerms" name="acceptTerms" />
                    <span>{{ 'buyer.checkout.acceptTermsPrefix' | hhTranslate }}
                      <a routerLink="/dieu-khoan-su-dung" target="_blank">{{ 'buyer.checkout.terms' | hhTranslate }}</a>,
                      <a routerLink="/chinh-sach/dat-hang" target="_blank">{{ 'buyer.checkout.orderPolicy' | hhTranslate }}</a>,
                      <a routerLink="/chinh-sach/thanh-toan" target="_blank">{{ 'buyer.checkout.paymentPolicy' | hhTranslate }}</a>,
                      <a routerLink="/chinh-sach/van-chuyen" target="_blank">{{ 'buyer.checkout.shippingPolicy' | hhTranslate }}</a>,
                      <a routerLink="/chinh-sach/doi-tra-hoan-tien" target="_blank">{{ 'buyer.checkout.returnPolicy' | hhTranslate }}</a>
                      {{ 'buyer.checkout.and' | hhTranslate }}
                      <a routerLink="/chinh-sach/bao-mat" target="_blank">{{ 'buyer.checkout.privacyPolicy' | hhTranslate }}</a>.
                    </span>
                  </label>
                  <button type="button" class="fx-btn-primary summary__cta" data-testid="place-order" [disabled]="busy() || !acceptTerms" (click)="checkout()">
                    {{ (busy() ? 'buyer.processing' : 'buyer.checkout.placeOrderAndPay') | hhTranslate: 'Place order — obliged to pay {{amount}}' : { amount: i18n.formatCurrency(q.total, 'VND') } }}
                  </button>
                  <p class="summary__hint">{{ 'buyer.checkout.obligationHint' | hhTranslate }}</p>
                </div>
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
    .summary__payment { border: 0; padding: 0; margin: 0; display: grid; gap: 6px; }
    .summary__payment legend { font-weight: var(--font-weight-semibold); margin-bottom: 4px; }
    .summary__radio { display: flex; align-items: center; gap: 8px; font-weight: normal; }
    .summary__edit { background: none; border: 0; color: var(--color-primary); cursor: pointer; padding: 0; text-decoration: underline; justify-self: start; }
    .review { display: grid; gap: 10px; }
    .review__lines { width: 100%; border-collapse: collapse; font-size: var(--font-size-caption); }
    .review__lines th, .review__lines td { text-align: left; padding: 4px; border-bottom: 1px solid var(--border-default); }
    .review__lines td:nth-child(n+2), .review__lines th:nth-child(n+2) { text-align: right; white-space: nowrap; }
    .review__details { display: grid; grid-template-columns: auto 1fr; gap: 4px 12px; margin: 0; font-size: var(--font-size-caption); }
    .review__details dt { color: var(--text-secondary); }
    .review__details dd { margin: 0; }
    .review__terms { display: flex; gap: 8px; align-items: flex-start; font-size: var(--font-size-caption); font-weight: normal; }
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
  note = "";
  /** New two-level address: house/street/hamlet, ward (xã/phường), province. */
  addressLine = "";
  ward = "";
  province = "";
  paymentMethod = "";
  acceptTerms = false;

  readonly step = signal<"details" | "review">("details");
  readonly quote = signal<CheckoutQuote | null>(null);
  readonly provinces = signal<string[]>([]);
  readonly paymentMethods = signal<string[]>(["bank_transfer", "cod"]);

  /** Shipping addresses of the company being bought for (empty for a personal purchase). */
  readonly companyAddresses = signal<BuyerCompanyAddress[]>([]);
  shippingAddressId = "";

  /** The chosen book address has no current province: the buyer picks one so the fee can be computed. */
  readonly needsProvinceFor = signal<string>("");
  needsProvince(): boolean {
    return !!this.shippingAddressId && this.needsProvinceFor() === this.shippingAddressId;
  }

  canReview(): boolean {
    const addressOk = this.shippingAddressId
      ? !this.needsProvince() || !!this.province
      : this.addressLine.trim().length >= 3 && this.ward.trim().length >= 2 && !!this.province;
    return addressOk && !!this.paymentMethod && !!this.quote();
  }

  deliverySummary(): string {
    if (this.shippingAddressId) {
      const a = this.companyAddresses().find((x) => x.id === this.shippingAddressId);
      return a ? [a.label, a.recipient, a.phone, a.line, a.ward, a.province || this.province].filter(Boolean).join(", ") : "";
    }
    return [this.addressLine.trim(), this.ward.trim(), this.province].filter(Boolean).join(", ");
  }

  /** Recomputes shipping and the total whenever the destination changes. */
  requote(): void {
    this.quote.set(null);
    const body = this.shippingAddressId
      ? { shippingAddressId: this.shippingAddressId, province: this.province || undefined }
      : this.province ? { province: this.province } : null;
    if (!body) return;
    this.api.quoteCheckout(body).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (quote) => {
        this.needsProvinceFor.set("");
        this.quote.set(quote);
        this.paymentMethods.set(quote.paymentMethods);
        if (!quote.paymentMethods.includes(this.paymentMethod)) this.paymentMethod = "";
      },
      error: (error) => {
        if (this.shippingAddressId && error?.error?.errorCode === "province_required") this.needsProvinceFor.set(this.shippingAddressId);
        else this.error.set(this.errors.message(error, "buyer.checkout.quoteError"));
      },
    });
  }

  review(): void {
    if (!this.canReview()) return;
    this.error.set("");
    this.acceptTerms = false;
    this.step.set("review");
  }

  edit(): void {
    this.step.set("details");
  }

  /** Company purchase: offer its address book. Personal purchase: offer the registered company address. */
  private prefillDeliveryAddress(): void {
    this.api.getShippingProvinces().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (list) => this.provinces.set(list.items),
    });
    this.api.getCompanyContext().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (context) => {
        const shipping = (context.addresses ?? []).filter((a) => a.kind === "shipping");
        this.companyAddresses.set(shipping);
        this.shippingAddressId = (shipping.find((a) => a.isDefault) ?? shipping[0])?.id ?? "";
        if (this.shippingAddressId) this.requote();
      },
    });
  }

  /** Reused across retries of one checkout so a lost response cannot place a second order. */
  private checkoutKey = newIdempotencyKey();

  checkout(): void {
    if (this.busy() || !this.acceptTerms || this.step() !== "review") return;
    this.busy.set(true);
    this.error.set("");
    const common = {
      poNumber: this.poNumber.trim(),
      note: this.note.trim(),
      paymentMethod: this.paymentMethod,
      acceptTerms: this.acceptTerms,
      termsVersion: LEGAL_TERMS_VERSION,
      province: this.province || undefined,
    };
    const details = this.shippingAddressId
      ? { ...common, shippingAddressId: this.shippingAddressId }
      : { ...common, deliveryAddress: [this.addressLine.trim(), this.ward.trim()].filter(Boolean).join(", ") };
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
