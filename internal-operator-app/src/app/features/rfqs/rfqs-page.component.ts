import { DatePipe, DecimalPipe } from "@angular/common";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
  signal,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import {
  HisHopeApiErrorMessageService as ApiErrorMessageService,
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { HisHopeCommerceRfqDto } from "@his-hope/frontend-foundation/contracts";
import { CommerceApiService } from "../../core/services/commerce-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

/** Operator's unsent answer to an RFQ; validUntil is a yyyy-MM-dd date input value. */
interface RfqDraft {
  quotedTotal: number;
  operatorNotes: string;
  status: string;
  validUntil: string;
  /** Unit price per product id; empty means a total-only quote. */
  linePrices: Record<string, number | null>;
}

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    DatePipe,
    DecimalPipe,
    FormsModule,
    HisHopeActionButtonComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeSelectComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
  ],
  templateUrl: "./rfqs-page.component.html",
  styleUrls: ["./rfqs-page.component.scss"],
})
export class RfqsPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly errors = inject(ApiErrorMessageService);
  readonly i18n = inject(HisHopeI18nService);

  readonly loading = signal(true);
  readonly error = signal("");
  /** Problem with one answer (shown above the list, which stays visible). */
  readonly respondError = signal("");
  readonly rfqs = signal<HisHopeCommerceRfqDto[]>([]);
  tenantLabel: string | null = null;
  readonly drafts = signal<Record<string, RfqDraft>>({});
  /** SKU and name per product id (empty when the operator cannot read the catalog: ids are shown). */
  readonly productNames = signal<Record<string, string>>({});

  productLabel(productId: string): string {
    return this.productNames()[productId] ?? productId.slice(0, 8);
  }

  /** Sum of quantity × unit price when every line is priced, otherwise null. */
  lineTotal(rfq: HisHopeCommerceRfqDto): number | null {
    const prices = this.draftFor(rfq).linePrices;
    let total = 0;
    for (const line of rfq.lines) {
      const price = prices[line.productId];
      if (price === null || price === undefined || Number.isNaN(price)) return null;
      total += Math.round(price) * line.quantity;
    }
    return rfq.lines.length ? total : null;
  }

  private somePriced(rfq: HisHopeCommerceRfqDto): boolean {
    const prices = this.draftFor(rfq).linePrices;
    return rfq.lines.some((line) => prices[line.productId] !== null && prices[line.productId] !== undefined);
  }

  setLinePrice(rfq: HisHopeCommerceRfqDto, productId: string, value: number | string | null): void {
    const draft = this.draftFor(rfq);
    const price = value === null || value === "" ? null : Number(value);
    this.updateDraft(rfq.id, { linePrices: { ...draft.linePrices, [productId]: price } });
  }

  get pageSubtitle(): string {
    this.i18n.locale();
    return this.i18n.t("operator.rfq.tenantScope", "Tenant: {{tenant}}", {
      tenant: this.tenantLabel ?? this.i18n.t("customerPortal.tenantUnknown", "—"),
    });
  }

  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((label) => {
        this.tenantLabel = label;
        this.cdr.markForCheck();
      });

    this.tenantContext.activeTenantKey$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        this.loadRfqs();
        this.loadProductNames();
      });
  }

  draftFor(rfq: HisHopeCommerceRfqDto) {
    const existing = this.drafts()[rfq.id];
    if (existing) return existing;
    return {
      quotedTotal: rfq.quotedTotal ?? 0,
      operatorNotes: rfq.operatorNotes ?? "",
      status: rfq.status === "submitted" || rfq.status === "pending" ? "quoted" : rfq.status,
      validUntil: rfq.validUntil ? rfq.validUntil.slice(0, 10) : "",
      linePrices: Object.fromEntries(rfq.lines.map((line) => [line.productId, line.quotedUnitPrice ?? null])),
    };
  }

  updateDraft(
    rfqId: string,
    patch: Partial<RfqDraft>,
  ): void {
    const rfq = this.rfqs().find((item) => item.id === rfqId);
    if (!rfq) return;
    this.drafts.set({
      ...this.drafts(),
      [rfqId]: { ...this.draftFor(rfq), ...patch },
    });
  }

  /** RFQ being answered: blocks a second click from sending the quote twice. */
  readonly responding = signal<string | null>(null);

  respond(rfq: HisHopeCommerceRfqDto): void {
    if (this.responding()) return;
    const draft = this.draftFor(rfq);
    const lineTotal = draft.status === "quoted" ? this.lineTotal(rfq) : null;
    if (draft.status === "quoted" && lineTotal === null && this.somePriced(rfq)) {
      this.respondError.set("operator.rfq.linePricesIncomplete");
      return;
    }
    this.respondError.set("");
    this.responding.set(rfq.id);
    this.api
      .respondToRfq(rfq.id, {
        quotedTotal: lineTotal ?? draft.quotedTotal,
        linePrices: lineTotal === null ? null
          : rfq.lines.map((line) => ({ productId: line.productId, unitPrice: draft.linePrices[line.productId] as number })),
        operatorNotes: draft.operatorNotes,
        status: draft.status,
        // End of the chosen day, local time; empty lets the API use its 14-day default.
        validUntil: draft.validUntil ? new Date(`${draft.validUntil}T23:59:59`).toISOString() : null,
      }, rfq.version ?? undefined)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.rfqs.set(this.rfqs().map((item) => (item.id === updated.id ? updated : item)));
          this.responding.set(null);
          this.cdr.markForCheck();
        },
        error: (err) => {
          this.error.set(this.errors.message(err, "operator.rfq.error"));
          this.responding.set(null);
          this.cdr.markForCheck();
        },
      });
  }

  private loadProductNames(): void {
    this.api
      .getAdminProducts()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (list) => {
          this.productNames.set(Object.fromEntries(
            (list.items ?? []).map((row) => [row.product.id, `${row.product.sku} · ${row.product.name}`])));
          this.cdr.markForCheck();
        },
        error: () => this.productNames.set({}),
      });
  }

  private loadRfqs(): void {
    this.loading.set(true);
    this.error.set("");
    this.api
      .getRfqs()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => {
          this.rfqs.set(response.items ?? []);
          this.loading.set(false);
          this.cdr.markForCheck();
        },
        error: (err) => {
          this.error.set(this.errors.message(err, "operator.rfq.error"));
          this.loading.set(false);
          this.cdr.markForCheck();
        },
      });
  }
}
