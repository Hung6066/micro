import { DatePipe, DecimalPipe } from "@angular/common";
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, MisaAmisItem, MisaMapping, MisaStatus, MisaSyncItem } from "../../core/services/commerce-api.service";

type Tab = "queue" | "mapping";

/**
 * MISA sync: what Commerce sent to AMIS Kế toán (customers, sales vouchers, receipts) and meInvoice (VAT invoices), with
 * retry, and which AMIS item each SKU books to.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, DecimalPipe, FormsModule, HisHopeActionButtonComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeStateComponent, HisHopeTranslatePipe],
  template: `
    <hh-page-layout data-testid="operator-misa">
      <hh-page-header hhPageHeader [title]="'operator.misa.title' | hhTranslate: 'MISA sync'" />

      @if (status(); as s) {
        <section class="summary">
          <p>
            <strong>{{ 'operator.misa.sync' | hhTranslate: 'Sync' }}:</strong>
            {{ (s.enabled ? 'operator.misa.on' : 'operator.misa.off') | hhTranslate: (s.enabled ? 'on' : 'off') }}
            @if (s.syncFrom) { · {{ 'operator.misa.since' | hhTranslate: 'from' }} {{ s.syncFrom | date: 'dd/MM/yyyy' }} }
          </p>
          <p>
            <strong>AMIS:</strong> {{ (s.amis.configured ? 'operator.misa.configured' : 'operator.misa.notConfigured') | hhTranslate: '' }}
            · {{ count('amis:pending') }} {{ 'operator.misa.status.pending' | hhTranslate: 'pending' }}
            · {{ count('amis:sent') }} {{ 'operator.misa.status.sent' | hhTranslate: 'sent' }}
            · {{ count('amis:done') }} {{ 'operator.misa.status.done' | hhTranslate: 'done' }}
            · <span [class.bad]="(count('amis:failed')) > 0">{{ count('amis:failed') }} {{ 'operator.misa.status.failed' | hhTranslate: 'failed' }}</span>
          </p>
          <p>
            <strong>meInvoice:</strong> {{ (s.meInvoice.configured ? 'operator.misa.configured' : 'operator.misa.notConfigured') | hhTranslate: '' }}
            @if (s.meInvoice.invSeries) { · {{ s.meInvoice.invSeries }} }
            · {{ count('meinvoice:done') }} {{ 'operator.misa.issued' | hhTranslate: 'issued' }}
            · <span [class.bad]="(count('meinvoice:failed')) > 0">{{ count('meinvoice:failed') }} {{ 'operator.misa.status.failed' | hhTranslate: 'failed' }}</span>
          </p>
          <hh-action-button kind="secondary" icon="wifi_tethering" (pressed)="check()" [label]="'operator.misa.check' | hhTranslate: 'Check connection'" [disabled]="busy()" />
          @if (checkResult()) { <p class="check">{{ checkResult() }}</p> }
        </section>
      }

      <nav class="tabs" role="tablist">
        <button type="button" role="tab" [attr.aria-selected]="tab() === 'queue'" [class.active]="tab() === 'queue'" (click)="tab.set('queue')">
          {{ 'operator.misa.tabQueue' | hhTranslate: 'Documents' }}
        </button>
        <button type="button" role="tab" [attr.aria-selected]="tab() === 'mapping'" [class.active]="tab() === 'mapping'" (click)="openMapping()">
          {{ 'operator.misa.tabMapping' | hhTranslate: 'AMIS item codes' }}
          @if (unmapped() > 0) { <span class="pill">{{ unmapped() }}</span> }
        </button>
      </nav>

      @if (error()) { <hh-state kind="error" [message]="error()" /> }

      @if (tab() === 'queue') {
        <form class="toolbar" (ngSubmit)="load(1)">
          <select name="target" [(ngModel)]="target" [attr.aria-label]="'operator.misa.target' | hhTranslate: 'System'">
            <option value="">{{ 'operator.misa.allTargets' | hhTranslate: 'AMIS + meInvoice' }}</option>
            <option value="amis">AMIS</option>
            <option value="meinvoice">meInvoice</option>
          </select>
          <select name="status" [(ngModel)]="statusFilter" [attr.aria-label]="'operator.misa.statusLabel' | hhTranslate: 'Status'">
            <option value="">{{ 'operator.misa.allStatuses' | hhTranslate: 'All' }}</option>
            @for (st of statuses; track st) { <option [value]="st">{{ 'operator.misa.status.' + st | hhTranslate: st }}</option> }
          </select>
          <hh-action-button kind="secondary" icon="search" type="submit" [label]="'common.search' | hhTranslate: 'Search'" [disabled]="busy()" />
        </form>
        @if (!items().length && !busy()) { <hh-state kind="empty" [message]="'operator.misa.empty' | hhTranslate: 'Nothing sent to MISA yet.'" /> }
        @if (items().length) {
          <table class="grid">
            <thead>
              <tr>
                <th>{{ 'operator.misa.document' | hhTranslate: 'Document' }}</th>
                <th>{{ 'operator.misa.date' | hhTranslate: 'Date' }}</th>
                <th class="num">{{ 'operator.misa.amount' | hhTranslate: 'Amount' }}</th>
                <th>{{ 'operator.misa.statusLabel' | hhTranslate: 'Status' }}</th>
                <th>{{ 'operator.misa.detail' | hhTranslate: 'Detail' }}</th>
                <th></th>
              </tr>
            </thead>
            <tbody>
              @for (i of items(); track i.id) {
                <tr>
                  <td>
                    <span class="kind">{{ i.target === 'amis' ? 'AMIS' : 'meInvoice' }} · {{ 'operator.misa.kind.' + i.kind | hhTranslate: i.kind }}</span>
                    <strong>{{ i.documentNo }}</strong>
                  </td>
                  <td>{{ i.documentDate | date: 'dd/MM/yyyy' }}</td>
                  <td class="num">{{ i.amount ? (i.amount | number: '1.0-0') : '' }}</td>
                  <td><span class="badge" [attr.data-status]="i.status">{{ 'operator.misa.status.' + i.status | hhTranslate: i.status }}</span></td>
                  <td class="detail">
                    @if (i.externalRef) { <div>{{ i.externalRef }}</div> }
                    @if (i.lastError) { <div class="err">{{ i.lastError }}</div> }
                  </td>
                  <td>
                    @if (i.status === 'failed' || i.status === 'pending') {
                      <hh-action-button kind="secondary" icon="refresh" (pressed)="retry(i)" [label]="'operator.misa.retry' | hhTranslate: 'Send again'" [disabled]="busy()" />
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
        @if (page() > 1 || hasMore()) {
          <div class="pager">
            <hh-action-button kind="secondary" icon="chevron_left" (pressed)="load(page() - 1)" [label]="'common.previous' | hhTranslate: 'Previous'" [disabled]="busy() || page() <= 1" />
            <hh-action-button kind="secondary" icon="chevron_right" (pressed)="load(page() + 1)" [label]="'common.next' | hhTranslate: 'Next'" [disabled]="busy() || !hasMore()" />
          </div>
        }
      } @else {
        <p class="hint">{{ 'operator.misa.mappingHint' | hhTranslate: 'Each SKU must point to an AMIS item; unit, warehouse and revenue account are copied from AMIS.' }}</p>
        @if (amisError()) { <hh-state kind="error" [message]="amisError()" /> }
        <datalist id="amis-items">
          @for (a of amisItems(); track a.code) { <option [value]="a.code">{{ a.name }} ({{ a.unitName }})</option> }
        </datalist>
        <table class="grid">
          <thead>
            <tr>
              <th>SKU</th>
              <th>{{ 'operator.misa.product' | hhTranslate: 'Product' }}</th>
              <th>{{ 'operator.misa.itemCode' | hhTranslate: 'AMIS item code' }}</th>
              <th>{{ 'operator.misa.unit' | hhTranslate: 'Unit' }}</th>
              <th>{{ 'operator.misa.stock' | hhTranslate: 'Warehouse' }}</th>
              <th>{{ 'operator.misa.saleAccount' | hhTranslate: 'Revenue acct.' }}</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            @for (m of mappings(); track m.sku) {
              <tr [class.inactive]="!m.active">
                <td>{{ m.sku }}</td>
                <td>{{ m.productName }}</td>
                <td>
                  <input [name]="'code-' + m.sku" list="amis-items" [(ngModel)]="drafts[m.sku].itemCode" (ngModelChange)="pick(m.sku, $event)" maxlength="100" />
                  @if (drafts[m.sku].itemName) { <small>{{ drafts[m.sku].itemName }}</small> }
                </td>
                <td><input [name]="'unit-' + m.sku" [(ngModel)]="drafts[m.sku].unitName" maxlength="50" class="short" /></td>
                <td><input [name]="'stock-' + m.sku" [(ngModel)]="drafts[m.sku].stockCode" maxlength="50" class="short" /></td>
                <td><input [name]="'acct-' + m.sku" [(ngModel)]="drafts[m.sku].saleAccount" maxlength="20" class="short" /></td>
                <td><hh-action-button kind="primary" icon="save" (pressed)="save(m)" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="busy()" /></td>
              </tr>
            }
          </tbody>
        </table>
      }
    </hh-page-layout>
  `,
  styles: [`
    .summary { border: 1px solid var(--border-subtle); border-radius: var(--radius-card); padding: var(--space-md); margin-bottom: var(--space-md); display: grid; gap: var(--space-xs); }
    .summary p { margin: 0; }
    .bad, .err { color: var(--color-danger, #b3261e); }
    .check { color: var(--text-secondary); }
    .tabs { display: flex; gap: var(--space-xs); margin-bottom: var(--space-md); border-bottom: 1px solid var(--border-subtle); }
    .tabs button { background: none; border: 0; padding: var(--space-sm) var(--space-md); cursor: pointer; color: var(--text-secondary); border-bottom: 2px solid transparent; }
    .tabs button.active { color: var(--color-primary); border-bottom-color: var(--color-primary); font-weight: var(--font-weight-bold); }
    .pill { margin-left: var(--space-xs); background: var(--color-danger, #b3261e); color: #fff; border-radius: 999px; padding: 0 6px; font-size: var(--font-size-caption); }
    .toolbar, .pager { display: flex; gap: var(--space-sm); align-items: center; margin-bottom: var(--space-md); flex-wrap: wrap; }
    .grid { width: 100%; border-collapse: collapse; }
    .grid th, .grid td { text-align: left; padding: var(--space-xs) var(--space-sm); border-bottom: 1px solid var(--border-subtle); vertical-align: top; }
    .grid .num { text-align: right; }
    .kind { display: block; font-size: var(--font-size-caption); color: var(--text-secondary); }
    .badge { font-size: var(--font-size-caption); font-weight: var(--font-weight-bold); }
    .badge[data-status="failed"] { color: var(--color-danger, #b3261e); }
    .badge[data-status="done"] { color: var(--color-primary); }
    .detail { max-width: 28rem; font-size: var(--font-size-caption); word-break: break-word; }
    .hint { color: var(--text-secondary); }
    input.short { width: 6rem; }
    td small { display: block; color: var(--text-secondary); }
    tr.inactive { opacity: 0.6; }
  `],
})
export class MisaSyncPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);

  readonly statuses = ["pending", "sent", "done", "failed"];
  readonly tab = signal<Tab>("queue");
  readonly status = signal<MisaStatus | null>(null);
  readonly items = signal<MisaSyncItem[]>([]);
  readonly mappings = signal<MisaMapping[]>([]);
  readonly amisItems = signal<MisaAmisItem[]>([]);
  readonly page = signal(1);
  readonly hasMore = signal(false);
  readonly busy = signal(false);
  readonly error = signal("");
  readonly amisError = signal("");
  readonly checkResult = signal("");
  readonly unmapped = computed(() => this.mappings().filter((m) => m.active && !m.itemCode).length);
  target = "";
  statusFilter = "";

  count(key: string): number {
    return this.status()?.counts[key] ?? 0;
  }
  drafts: Record<string, Omit<MisaMapping, "sku" | "productName" | "active">> = {};

  ngOnInit(): void {
    this.api.getMisaStatus().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (s) => this.status.set(s),
      error: (e) => this.error.set(this.errors.message(e, "operator.misa.loadFailed")),
    });
    this.loadMappings();
    this.load(1);
  }

  load(page: number): void {
    this.busy.set(true);
    this.error.set("");
    this.api.getMisaItems(this.target, this.statusFilter, page).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        this.items.set(result.items);
        this.page.set(result.page);
        this.hasMore.set(result.hasMore);
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.misa.loadFailed")); this.busy.set(false); },
    });
  }

  retry(item: MisaSyncItem): void {
    this.busy.set(true);
    this.api.retryMisaItem(item.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.items.set(this.items().map((i) => (i.id === item.id ? { ...i, status: "pending", lastError: "" } : i)));
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.misa.retryFailed")); this.busy.set(false); },
    });
  }

  check(): void {
    this.busy.set(true);
    this.checkResult.set("");
    this.api.checkMisa().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (r) => {
        const describe = (name: string, x: { ok: boolean; errorCode: string; errorMessage: string } | null) =>
          !x ? `${name}: chưa cấu hình` : x.ok ? `${name}: OK` : `${name}: lỗi ${[x.errorCode, x.errorMessage].filter(Boolean).join(" – ")}`;
        const parts = [describe("AMIS", r.amis), describe("meInvoice", r.meInvoice)];
        this.checkResult.set(parts.join(" · "));
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.misa.checkFailed")); this.busy.set(false); },
    });
  }

  openMapping(): void {
    this.tab.set("mapping");
    if (!this.amisItems().length) {
      this.api.getMisaAmisItems().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (r) => this.amisItems.set(r.items),
        error: (e) => this.amisError.set(this.errors.message(e, "operator.misa.amisItemsFailed")),
      });
    }
  }

  private loadMappings(): void {
    this.api.getMisaMappings().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (r) => {
        for (const m of r.items) {
          this.drafts[m.sku] ??= { itemCode: m.itemCode, itemName: m.itemName, unitName: m.unitName, stockCode: m.stockCode, itemType: m.itemType, saleAccount: m.saleAccount };
        }
        this.mappings.set(r.items);
      },
      error: (e) => this.error.set(this.errors.message(e, "operator.misa.loadFailed")),
    });
  }

  /** Picking an AMIS code copies its name, unit, type, warehouse and revenue account. */
  pick(sku: string, code: string): void {
    const item = this.amisItems().find((a) => a.code.toLowerCase() === (code ?? "").trim().toLowerCase());
    if (!item) return;
    const draft = this.drafts[sku];
    draft.itemName = item.name;
    draft.unitName = item.unitName;
    draft.itemType = item.itemType;
    draft.saleAccount = item.saleAccount || draft.saleAccount;
    draft.stockCode = item.stockCode || draft.stockCode;
  }

  save(mapping: MisaMapping): void {
    const draft = this.drafts[mapping.sku];
    this.busy.set(true);
    this.api.saveMisaMapping(mapping.sku, { ...draft, itemCode: draft.itemCode.trim() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.mappings.set(this.mappings().map((m) => (m.sku === mapping.sku ? { ...m, ...draft } : m)));
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.misa.saveFailed")); this.busy.set(false); },
    });
  }
}
