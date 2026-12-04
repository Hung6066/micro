import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { ActivatedRoute, RouterLink } from "@angular/router";
import { FormsModule } from "@angular/forms";
import { CommerceApiService, Order } from "../../core/services/commerce-api.service";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, HisHopeTranslatePipe, FormsModule],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        <a routerLink="/orders" class="back-link">{{ 'buyer.orders.back' | hhTranslate }}</a>
        @if (loading) {
          <div class="state">{{ 'buyer.orders.loading' | hhTranslate }}</div>
        } @else if (error) {
          <div class="state state--error">{{ error }}</div>
        } @else if (order) {
          <div class="page-head">
            <div>
              <p class="page-head__eyebrow">{{ 'buyer.orders.detailEyebrow' | hhTranslate }}</p>
              <h1>#{{ order.id.slice(0, 8) }}</h1>
              <p>{{ i18n.formatDateTime(order.createdAt) }} · {{ 'buyer.orders.status.' + order.status | hhTranslate: order.status }}</p>
            </div>
          </div>
          <article class="order fx-card">
            <ul>
              @for (line of order.lines; track line.productId) {
                <li>
                  <span>{{ line.name }} × {{ line.quantity }}</span>
                  <strong>{{ i18n.formatCurrency(line.unitPrice * line.quantity, order.currency || 'VND') }}</strong>
                </li>
              }
            </ul>
            @if (order.shippingFee !== undefined && order.shippingProvince) {
              <div class="vat">
                <span>{{ 'buyer.store.shipping' | hhTranslate }} ({{ order.shippingProvince }})</span>
                <span>{{ order.shippingFee ? i18n.formatCurrency(order.shippingFee, order.currency || 'VND') : ('buyer.checkout.freeShipping' | hhTranslate) }}</span>
              </div>
            }
            <div class="total">
              <span>{{ 'buyer.total' | hhTranslate }}</span>
              <strong>{{ i18n.formatCurrency(order.totalAmount, order.currency || 'VND') }}</strong>
            </div>
            @if (order.poNumber || order.deliveryAddress || order.deliveryNote) {
              <dl class="purchase">
                @if (order.poNumber) { <dt>{{ 'buyer.checkout.poNumber' | hhTranslate }}</dt><dd>{{ order.poNumber }}</dd> }
                @if (order.deliveryAddress) { <dt>{{ 'buyer.checkout.deliveryAddress' | hhTranslate }}</dt><dd>{{ order.deliveryAddress }}</dd> }
                @if (order.deliveryNote) { <dt>{{ 'buyer.checkout.note' | hhTranslate }}</dt><dd>{{ order.deliveryNote }}</dd> }
                @if (order.paymentMethod) { <dt>{{ 'buyer.checkout.paymentMethod' | hhTranslate }}</dt><dd>{{ 'buyer.checkout.payment.' + order.paymentMethod | hhTranslate }}</dd> }
                @if (order.termsVersion) {
                  <dt>{{ 'buyer.orders.termsApplied' | hhTranslate }}</dt>
                  <dd>{{ 'buyer.orders.termsVersion' | hhTranslate: 'Version {{version}}' : { version: order.termsVersion } }} — <a routerLink="/dieu-khoan-su-dung">{{ 'buyer.checkout.terms' | hhTranslate }}</a>, <a routerLink="/chinh-sach/doi-tra-hoan-tien">{{ 'buyer.checkout.returnPolicy' | hhTranslate }}</a></dd>
                }
              </dl>
            }
            @if (order.vatRate && order.vatAmount) {
              <div class="vat">
                <span>{{ 'buyer.orders.vatIncluded' | hhTranslate: 'VAT {{rate}}%' : { rate: vatPercent(order.vatRate) } }}</span>
                <span>{{ i18n.formatCurrency(order.vatAmount, order.currency || 'VND') }}</span>
              </div>
            }
            @if (cancellable(order)) {
              <button type="button" class="fx-btn-secondary action" data-testid="cancel-order" [disabled]="busy" (click)="cancel(order)">{{ 'buyer.orders.cancel' | hhTranslate }}</button>
            }
          </article>

          <article class="complaint fx-card" data-testid="order-complaint">
            <h2>{{ 'buyer.complaint.title' | hhTranslate }}</h2>
            <p class="hint">{{ 'buyer.complaint.hint' | hhTranslate }}</p>
            @if (complaintSent) {
              <p class="ok" role="status">{{ complaintSent }}</p>
            } @else {
              <form (ngSubmit)="sendComplaint(order)">
                <label>{{ 'buyer.complaint.category' | hhTranslate }}
                  <select [(ngModel)]="complaintCategory" name="complaintCategory" required>
                    @for (c of complaintCategories; track c) { <option [value]="c">{{ 'buyer.complaint.cat.' + c | hhTranslate }}</option> }
                  </select>
                </label>
                <label>{{ 'buyer.complaint.message' | hhTranslate }}
                  <textarea [(ngModel)]="complaintMessage" name="complaintMessage" rows="4" minlength="10" maxlength="2000" required></textarea>
                </label>
                <label>{{ 'buyer.complaint.phone' | hhTranslate }}
                  <input [(ngModel)]="complaintPhone" name="complaintPhone" maxlength="30" inputmode="tel" />
                </label>
                <p class="hint">{{ 'buyer.complaint.privacy' | hhTranslate }}</p>
                <button type="submit" class="fx-btn-primary" [disabled]="busy || complaintMessage.trim().length < 10">{{ 'buyer.complaint.send' | hhTranslate }}</button>
              </form>
            }
          </article>
        }
      </div>
    </section>
  `,
  styles: [`
    .back-link { display: inline-block; margin-bottom: 1.25rem; color: var(--color-primary); font-weight: var(--font-weight-bold); }
    .page-head__eyebrow { margin: 0 0 0.35rem; color: var(--color-primary); font-weight: var(--font-weight-extrabold); text-transform: uppercase; letter-spacing: 0.08em; font-size: var(--font-size-caption); }
    .page-head h1 { margin: 0 0 0.5rem; }
    .order { padding: 1.25rem; }
    ul { list-style: none; padding: 0; margin: 0 0 1rem; }
    li { display: flex; justify-content: space-between; gap: 1rem; padding: 0.75rem 0; border-bottom: 1px solid var(--border-default); }
    .total { display: flex; justify-content: space-between; font-size: var(--font-size-title-sm); }
    .purchase { display: grid; grid-template-columns: max-content 1fr; gap: 0.25rem 1rem; margin: 1rem 0 0; font-size: var(--font-size-caption); }
    .purchase dt { color: var(--text-secondary); }
    .purchase dd { margin: 0; overflow-wrap: anywhere; }
    .vat { display: flex; justify-content: space-between; margin-top: 0.5rem; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .state { padding: 2rem; text-align: center; }
    .action { margin-top: 1rem; }
    .complaint { padding: 1.25rem; margin-top: 1rem; display: grid; gap: 0.5rem; }
    .complaint h2 { margin: 0; font-size: var(--font-size-title-sm); }
    .complaint form { display: grid; gap: 0.75rem; }
    .complaint label { display: grid; gap: 0.35rem; font-weight: var(--font-weight-semibold); }
    .complaint input, .complaint select, .complaint textarea { padding: 0.6rem 0.75rem; border: 1px solid var(--border-default); border-radius: var(--radius-control); font: inherit; }
    .hint { margin: 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
    .ok { color: var(--color-primary); font-weight: var(--font-weight-semibold); }
  `],
})
export class OrderDetailPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly route = inject(ActivatedRoute);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly errors = inject(ApiErrorMessageService);
  readonly i18n = inject(HisHopeI18nService);

  loading = true;
  error = "";
  order: Order | null = null;

  busy = false;
  readonly complaintCategories = ["product_defect", "wrong_item", "missing_item", "delivery", "payment", "other"];
  complaintCategory = "product_defect";
  complaintMessage = "";
  complaintPhone = "";
  complaintSent = "";

  /** Nacoms has not confirmed the order yet (same rule as the API). */
  cancellable(order: Order): boolean {
    return ["pending", "pending_approval", "credit_review"].includes(order.status);
  }

  cancel(order: Order): void {
    if (!window.confirm(this.i18n.t("buyer.orders.cancelConfirm", "Cancel this order?"))) return;
    this.busy = true;
    this.api.cancelOrder(order.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.order = updated; this.busy = false; this.cdr.markForCheck(); },
      error: (error) => { this.error = this.errors.message(error, "buyer.orders.cancelError"); this.busy = false; this.cdr.markForCheck(); },
    });
  }

  sendComplaint(order: Order): void {
    this.busy = true;
    this.api.createComplaint({ orderId: order.id, category: this.complaintCategory, message: this.complaintMessage.trim(), contactPhone: this.complaintPhone.trim() })
      .pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (complaint) => {
          this.complaintSent = this.i18n.t("buyer.complaint.sent", "Complaint {{code}} received.", { code: complaint.id.slice(0, 8).toUpperCase() });
          this.busy = false;
          this.cdr.markForCheck();
        },
        error: (error) => { this.error = this.errors.message(error, "buyer.complaint.error"); this.busy = false; this.cdr.markForCheck(); },
      });
  }

  vatPercent(rate: number): string {
    return String(Math.round(rate * 10000) / 100);
  }

  ngOnInit(): void {
    const orderId = this.route.snapshot.paramMap.get("orderId");
    if (!orderId) {
      this.error = "buyer.orders.error";
      this.loading = false;
      return;
    }
    this.api.getOrder(orderId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (order) => {
        this.order = order;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: (error) => {
        this.error = this.errors.message(error, "buyer.orders.error");
        this.loading = false;
        this.cdr.markForCheck();
      },
    });
  }
}
