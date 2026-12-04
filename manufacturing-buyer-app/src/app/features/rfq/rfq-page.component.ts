import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  inject,
  signal,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { DatePipe } from "@angular/common";
import { FormsModule } from "@angular/forms";
import { Router, RouterLink } from "@angular/router";
import { MatButtonModule } from "@angular/material/button";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import {
  CommerceApiService,
  ProductCatalogItem,
  Rfq,
} from "../../core/services/commerce-api.service";
import { newIdempotencyKey } from "../../core/utils/idempotency-key.util";

interface RfqDraftLine {
  productId: string;
  quantity: number;
  notes: string;
}

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, MatButtonModule, DatePipe, HisHopeTranslatePipe, RouterLink],
  templateUrl: "./rfq-page.component.html",
  styleUrls: ["./rfq-page.component.scss"],
})
export class RfqPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly errors = inject(ApiErrorMessageService);
  readonly i18n = inject(HisHopeI18nService);

  readonly loading = signal(true);
  readonly submitting = signal(false);
  readonly error = signal("");
  readonly statusKey = signal("");
  readonly products = signal<ProductCatalogItem[]>([]);
  readonly rfqs = signal<Rfq[]>([]);
  message = "";
  lines: RfqDraftLine[] = [];

  ngOnInit(): void {
    this.api
      .getProducts()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => {
          const items = response.items ?? [];
          this.products.set(items);
          this.lines = items.slice(0, 1).map((product) => ({
            productId: product.id,
            quantity: Math.max(product.minOrderQty, 1),
            notes: "",
          }));
          this.loading.set(false);
        },
        error: (err) => {
          this.error.set(this.errors.message(err, "buyer.rfq.errorLoad"));
          this.loading.set(false);
        },
      });

    this.loadRfqs();
  }

  productName(productId: string): string {
    return this.products().find((product) => product.id === productId)?.name ?? productId;
  }

  addLine(): void {
    const first = this.products()[0];
    if (!first) return;
    this.lines = [
      ...this.lines,
      { productId: first.id, quantity: Math.max(first.minOrderQty, 1), notes: "" },
    ];
  }

  removeLine(index: number): void {
    if (this.lines.length <= 1) return;
    this.lines = this.lines.filter((_, i) => i !== index);
  }

  onProductChange(line: RfqDraftLine): void {
    const product = this.products().find((item) => item.id === line.productId);
    if (product && line.quantity < product.minOrderQty) {
      line.quantity = product.minOrderQty;
    }
  }

  /** Reused across retries of one RFQ so a lost response cannot submit it twice. */
  private submitKey = newIdempotencyKey();

  /** The template marks fields required; the submit path must enforce the same rules. */
  canSubmit(): boolean {
    return (
      this.message.trim().length > 0 &&
      this.lines.length > 0 &&
      this.lines.every((line) => !!line.productId && Number.isInteger(line.quantity) && line.quantity > 0)
    );
  }

  submit(): void {
    if (this.submitting()) return;
    if (!this.canSubmit()) {
      this.statusKey.set("buyer.rfq.errorInvalid");
      return;
    }
    this.submitting.set(true);
    this.statusKey.set("");
    this.api
      .createRfq(
        {
          message: this.message.trim(),
          lines: this.lines.map((line) => ({
            productId: line.productId,
            quantity: line.quantity,
            notes: line.notes || null,
          })),
        },
        this.submitKey,
      )
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.submitKey = newIdempotencyKey();
          this.statusKey.set("buyer.rfq.success");
          this.message = "";
          this.lines = this.lines.slice(0, 1).map((line) => {
            const product = this.products().find((item) => item.id === line.productId);
            return { productId: line.productId, quantity: Math.max(product?.minOrderQty ?? 1, 1), notes: "" };
          });
          this.submitting.set(false);
          this.loadRfqs();
        },
        error: (err) => {
          this.statusKey.set(this.errors.message(err, "buyer.rfq.errorSubmit"));
          this.submitting.set(false);
        },
      });
  }

  private readonly router = inject(Router);

  /** RFQ being turned into an order (blocks a double click). */
  readonly ordering = signal<string | null>(null);

  hasLinePrices(rfq: Rfq): boolean {
    return rfq.lines.length > 0 && rfq.lines.every((line) => line.quotedUnitPrice !== null && line.quotedUnitPrice !== undefined);
  }

  /** Accepted quote → order at the quoted prices; the order then follows company approval as a checkout would. */
  orderFromQuote(rfq: Rfq): void {
    if (this.ordering()) return;
    this.ordering.set(rfq.id);
    this.statusKey.set("");
    this.api
      .orderFromQuote(rfq.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (order) => {
          this.ordering.set(null);
          void this.router.navigate(["/orders", order.id]);
        },
        error: (err) => {
          this.statusKey.set(this.errors.message(err, "buyer.rfq.orderError"));
          this.ordering.set(null);
        },
      });
  }

  /** RFQ whose quote is being answered (blocks a double click). */
  readonly deciding = signal<string | null>(null);

  isExpired(rfq: Rfq): boolean {
    return !!rfq.validUntil && new Date(rfq.validUntil).getTime() <= Date.now();
  }

  decide(rfq: Rfq, decision: "accept" | "reject"): void {
    if (this.deciding()) return;
    this.deciding.set(rfq.id);
    this.statusKey.set("");
    this.api
      .decideRfq(rfq.id, decision)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.rfqs.set(this.rfqs().map((item) => (item.id === updated.id ? updated : item)));
          this.statusKey.set(decision === "accept" ? "buyer.rfq.acceptedNotice" : "buyer.rfq.rejectedNotice");
          this.deciding.set(null);
        },
        error: (err) => {
          this.statusKey.set(this.errors.message(err, "buyer.rfq.decisionError"));
          this.deciding.set(null);
        },
      });
  }

  private loadRfqs(): void {
    this.api
      .getRfqs()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => this.rfqs.set(response.items ?? []),
      });
  }
}
