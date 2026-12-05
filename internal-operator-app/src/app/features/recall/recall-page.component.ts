import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { DatePipe, DecimalPipe } from "@angular/common";
import { FormsModule } from "@angular/forms";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { HisHopeLotDto } from "@his-hope/frontend-foundation/contracts";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { RequiresPermissionDirective } from "../../core/directives/requires-permission.directive";
import { MfgPermission } from "../../core/services/operator-permission.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { OperatorPrintService } from "../../core/print/operator-print.service";
import { RecallApiService, RecallDrill, RecallReport } from "./recall-api.service";
import { buildRecallPrintDocument, recallPrintRowCount } from "./recall-print";

/**
 * Recall and mock recall (ISO 22000 / FSSC 22000 / BRCGS): pick a lot, see one step back
 * (inputs, suppliers, purchase orders) and one step forward (output lots, batches, customer orders),
 * what was actually shipped to customers, download the report as CSV or print it (save as PDF from the
 * print dialog), and run timed recall drills.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, DecimalPipe, FormsModule, HisHopePageLayoutComponent, HisHopePageHeaderComponent, HisHopeActionButtonComponent, HisHopeTranslatePipe, RequiresPermissionDirective],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader
        [title]="'operator.recall.title' | hhTranslate: 'Recall & mock recall'"
        [subtitle]="'operator.recall.subtitle' | hhTranslate: 'One step back, one step forward and the customers affected, for any lot.'" />

      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

      <section class="panel">
        <form class="toolbar" (ngSubmit)="loadReport()">
          <label class="field">
            <span>{{ 'operator.recall.lot' | hhTranslate: 'Lot' }}</span>
            <select name="lot" [ngModel]="lotId()" (ngModelChange)="lotId.set($event)" required>
              <option value="">{{ 'operator.recall.chooseLot' | hhTranslate: 'Choose a lot' }}</option>
              @for (lot of lots(); track lot.id) {
                <option [value]="lot.id">{{ lot.sku }} · {{ lot.quantity | number: '1.0-3' }} {{ lot.uom }} · {{ lot.disposition }} · {{ lot.createdAt | date: 'shortDate' }}</option>
              }
            </select>
          </label>
          <hh-action-button kind="primary" icon="manage_search" type="submit"
            [label]="'operator.recall.trace' | hhTranslate: 'Trace'" [disabled]="busy() || !lotId()" />
          @if (report()) {
            <hh-action-button kind="secondary" icon="download" (pressed)="downloadCsv()"
              [label]="'operator.recall.downloadCsv' | hhTranslate: 'Download CSV'" [disabled]="busy()" />
            <hh-action-button kind="secondary" icon="print" (pressed)="printReport()" data-testid="recall-print"
              [label]="'operator.print.button' | hhTranslate: 'Print / PDF'" [disabled]="busy()" />
          }
        </form>
      </section>

      @if (report(); as r) {
        <section class="panel">
          <h2>{{ r.lot.sku }} · {{ r.lot.lotCode }}</h2>
          <p class="meta">
            {{ 'operator.recall.disposition' | hhTranslate: 'Disposition' }}: <strong>{{ r.lot.disposition }}</strong>
            · {{ 'operator.recall.generated' | hhTranslate: 'Generated' }} {{ r.generatedAt | date: 'medium' }} {{ 'operator.recall.by' | hhTranslate: 'by' }} {{ r.generatedBy }}
          </p>
          <div class="kpis">
            <div><span>{{ 'operator.recall.produced' | hhTranslate: 'Produced' }}</span><strong>{{ r.totals.quantityProduced | number: '1.0-3' }} {{ r.totals.uom }}</strong></div>
            <div><span>{{ 'operator.recall.inStock' | hhTranslate: 'In stock' }}</span><strong>{{ r.totals.quantityInStock | number: '1.0-3' }}</strong></div>
            <div><span>{{ 'operator.recall.allocated' | hhTranslate: 'Allocated to orders' }}</span><strong>{{ r.totals.quantityAllocated | number: '1.0-3' }}</strong></div>
            <div><span>{{ 'operator.recall.suppliers' | hhTranslate: 'Suppliers' }}</span><strong>{{ r.totals.supplierCount }}</strong></div>
            <div><span>{{ 'operator.recall.downstreamLots' | hhTranslate: 'Downstream lots' }}</span><strong>{{ r.totals.downstreamLotCount }}</strong></div>
            <div><span>{{ 'operator.recall.customerOrders' | hhTranslate: 'Customer orders' }}</span><strong>{{ r.totals.customerOrderCount }}</strong></div>
            <div><span>{{ 'operator.recall.shipped' | hhTranslate: 'Shipped' }}</span><strong>{{ (r.totals.quantityShipped ?? 0) | number: '1.0-3' }} / {{ r.totals.quantityProduced | number: '1.0-3' }} {{ r.totals.uom }}</strong></div>
            <div><span>{{ 'operator.recall.customersShipped' | hhTranslate: 'Customers shipped to' }}</span><strong>{{ r.totals.shippedCustomerCount ?? 0 }}</strong></div>
          </div>
        </section>

        <div class="columns">
          <section class="panel">
            <h3>{{ 'operator.recall.oneStepBack' | hhTranslate: 'One step back' }}</h3>
            <h4>{{ 'operator.recall.inputLots' | hhTranslate: 'Input lots' }}</h4>
            @for (input of r.oneStepBack.inputLots; track input.lotId + input.batchNumber) {
              <div class="row"><strong>{{ input.sku }} · {{ input.lotCode }}</strong><span>{{ input.quantityUsed | number: '1.0-3' }} {{ input.uom }}</span><small>{{ input.disposition }}{{ input.batchNumber ? ' · ' + input.batchNumber : '' }}</small></div>
            } @empty { <p class="empty">{{ 'operator.recall.none' | hhTranslate: 'None' }}</p> }
            <h4>{{ 'operator.recall.supplierReceipts' | hhTranslate: 'Supplier receipts' }}</h4>
            @for (receipt of r.oneStepBack.supplierReceipts; track receipt.receiptNumber + receipt.lotId) {
              <div class="row"><strong>{{ receipt.supplierName }} ({{ receipt.supplierCode }})</strong><span>{{ receipt.purchaseOrderNumber }} · {{ receipt.receiptNumber }} · {{ receipt.acceptedQuantity | number: '1.0-3' }} {{ receipt.uom }}</span><small>{{ 'operator.recall.supplierLot' | hhTranslate: 'Supplier lot' }} {{ receipt.supplierLotCode }}{{ receipt.supplierContactPhone ? ' · ' + receipt.supplierContactPhone : '' }}</small></div>
            } @empty { <p class="empty">{{ 'operator.recall.none' | hhTranslate: 'None' }}</p> }
          </section>

          <section class="panel">
            <h3>{{ 'operator.recall.oneStepForward' | hhTranslate: 'One step forward' }}</h3>
            <h4>{{ 'operator.recall.outputLots' | hhTranslate: 'Output lots' }}</h4>
            @for (output of r.oneStepForward.outputLots; track output.lotId) {
              <div class="row"><strong>{{ output.sku }} · {{ output.lotCode }}</strong><span>{{ output.quantityFromStartingLot | number: '1.0-3' }} {{ output.uom }} · {{ output.processStep }}</span><small>{{ output.disposition }} · {{ output.producedAt | date: 'short' }}</small></div>
            } @empty { <p class="empty">{{ 'operator.recall.none' | hhTranslate: 'None' }}</p> }
            <h4>{{ 'operator.recall.customerOrders' | hhTranslate: 'Customer orders' }}</h4>
            @for (order of r.customerOrders; track order.salesOrderId + order.lotCode) {
              <div class="row"><strong>{{ order.customerId || ('operator.recall.unknownCustomer' | hhTranslate: 'Unknown customer') }}</strong><span>{{ order.sku }} · {{ order.lotCode }} · {{ order.quantity | number: '1.0-3' }} {{ order.uom }}</span><small>{{ order.salesOrderId }} · {{ order.reservationStatus }}</small></div>
            } @empty { <p class="empty">{{ 'operator.recall.noCustomers' | hhTranslate: 'No customer orders received this stock.' }}</p> }
          </section>
        </div>

        <section class="panel shipped">
          <h3>{{ 'operator.recall.shippedTitle' | hhTranslate: 'Shipped to customers' }}</h3>
          <p class="meta">
            {{ 'operator.recall.quantityShipped' | hhTranslate: 'Quantity shipped' }}: <strong>{{ (r.totals.quantityShipped ?? 0) | number: '1.0-3' }} / {{ r.totals.quantityProduced | number: '1.0-3' }} {{ r.totals.uom }}</strong>
            · {{ 'operator.recall.customersShipped' | hhTranslate: 'Customers shipped to' }}: <strong>{{ r.totals.shippedCustomerCount ?? 0 }}</strong>
            · {{ 'operator.recall.shippedOrders' | hhTranslate: 'Shipped orders' }}: <strong>{{ r.totals.shippedOrderCount ?? 0 }}</strong>
          </p>
          @for (shipment of shipments(); track shipment.salesOrderId + shipment.lotId) {
            <div class="row shipment">
              <strong>{{ shipment.customerName }} <small>({{ shipment.customerId }})</small></strong>
              <span>{{ shipment.sku }} · {{ shipment.lotCode }} · {{ shipment.quantity | number: '1.0-3' }} {{ shipment.uom }}
                · {{ shipment.relation === 'starting' ? ('operator.recall.relationStarting' | hhTranslate: 'This lot') : ('operator.recall.relationDownstream' | hhTranslate: 'Downstream lot') }}</span>
              <small>{{ 'operator.recall.order' | hhTranslate: 'Order' }} {{ shipment.orderNumber }}
                · {{ 'operator.recall.shippedAt' | hhTranslate: 'Shipped on' }} {{ shipment.shippedAt | date: 'short' }}
                · {{ 'operator.recall.shipTo' | hhTranslate: 'Ship-to' }}: {{ shipment.shipTo || ('operator.recall.noShipTo' | hhTranslate: 'Not recorded') }}</small>
            </div>
          } @empty { <p class="empty">{{ 'operator.recall.noShipments' | hhTranslate: 'Nothing from this lot has been shipped to a customer.' }}</p> }
        </section>
      }

      <section class="panel">
        <h2>{{ 'operator.recall.drills' | hhTranslate: 'Mock recall drills' }}</h2>
        <form class="toolbar" opRequires="${MfgPermission.qualityApprove}" (ngSubmit)="startDrill()">
          <label class="field grow">
            <span>{{ 'operator.recall.scenario' | hhTranslate: 'Scenario' }}</span>
            <input name="scenario" [ngModel]="scenario()" (ngModelChange)="scenario.set($event)"
              [placeholder]="'operator.recall.scenarioHint' | hhTranslate: 'e.g. foreign body complaint from a retailer'" />
          </label>
          <label class="field narrow">
            <span>{{ 'operator.recall.targetMinutes' | hhTranslate: 'Target (minutes)' }}</span>
            <input name="target" type="number" min="15" max="1440" [ngModel]="targetMinutes()" (ngModelChange)="targetMinutes.set(+$event)" />
          </label>
          <hh-action-button kind="primary" icon="timer" type="submit"
            [label]="'operator.recall.startDrill' | hhTranslate: 'Start drill for this lot'" [disabled]="busy() || !lotId()" />
        </form>

        @for (drill of drills(); track drill.id) {
          <div class="row drill" [class.late]="drill.withinTarget === false">
            <strong>{{ drill.sku }} · {{ drill.lotCode }} — {{ drill.scenario || ('operator.recall.noScenario' | hhTranslate: 'No scenario') }}</strong>
            <span>
              {{ drill.status }} · {{ elapsed(drill) }} / {{ drill.targetMinutes }} {{ 'operator.recall.min' | hhTranslate: 'min' }}
              @if (drill.withinTarget === true) { · {{ 'operator.recall.withinTarget' | hhTranslate: 'within target' }} }
              @if (drill.withinTarget === false) { · {{ 'operator.recall.overTarget' | hhTranslate: 'over target' }} }
            </span>
            <small>{{ 'operator.recall.startedBy' | hhTranslate: 'Started by' }} {{ drill.startedBy }} · {{ drill.startedAt | date: 'short' }}
              @if (drill.completedBy) { · {{ 'operator.recall.completedBy' | hhTranslate: 'completed by' }} {{ drill.completedBy }} }</small>
            @if (!drill.completedAt) {
              <form class="toolbar inline" opRequires="${MfgPermission.qualityApprove}" (ngSubmit)="completeDrill(drill)">
                <input [name]="'notes-' + drill.id" [(ngModel)]="notes[drill.id]" [placeholder]="'operator.recall.notesHint' | hhTranslate: 'What was found, who was contacted'" />
                <hh-action-button kind="secondary" icon="task_alt" type="submit" [label]="'operator.recall.completeDrill' | hhTranslate: 'Complete drill'" [disabled]="busy()" />
              </form>
            }
          </div>
        } @empty { <p class="empty">{{ 'operator.recall.noDrills' | hhTranslate: 'No drills yet.' }}</p> }
      </section>
    </hh-page-layout>
  `,
  styles: [`
    :host { display: block; }
    .panel { margin-bottom: var(--space-lg); padding: var(--space-md); border: 1px solid var(--border-subtle); border-radius: var(--radius-card, 12px); background: var(--surface-raised); }
    .panel h2 { margin: 0 0 var(--space-xs); font-size: var(--font-size-title, 1.125rem); }
    .panel h3 { margin: 0 0 var(--space-sm); }
    .panel h4 { margin: var(--space-md) 0 var(--space-xs); font-size: var(--font-size-caption); color: var(--text-secondary); text-transform: uppercase; letter-spacing: .04em; }
    .toolbar { display: flex; flex-wrap: wrap; gap: var(--space-sm); align-items: flex-end; }
    .toolbar.inline { margin-top: var(--space-xs); align-items: center; }
    .field { display: grid; gap: 4px; min-width: min(320px, 100%); }
    .field.grow { flex: 1 1 280px; }
    .field.narrow { min-width: 120px; width: 140px; }
    .field span { font-size: var(--font-size-caption); color: var(--text-secondary); }
    select, input { min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface-base, var(--surface-raised)); color: var(--text-primary); font: inherit; max-width: 100%; }
    .toolbar.inline input { flex: 1 1 240px; }
    .meta { margin: 0 0 var(--space-md); color: var(--text-secondary); }
    .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); gap: var(--space-sm); }
    .kpis div { display: grid; gap: 2px; padding: var(--space-sm); border-radius: var(--radius-control); background: var(--surface-muted); }
    .kpis span { font-size: var(--font-size-caption); color: var(--text-secondary); }
    .columns { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(420px, 100%), 1fr)); gap: var(--space-lg); }
    .row { display: grid; gap: 2px; padding: var(--space-sm) 0; border-top: 1px solid var(--border-subtle); }
    .row small, .empty { color: var(--text-secondary); }
    .drill.late strong { color: var(--color-danger); }
    .error { color: var(--color-danger); }
  `],
})
export class RecallPageComponent implements OnInit {
  private readonly recall = inject(RecallApiService);
  private readonly manufacturing = inject(ManufacturingApiService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly printer = inject(OperatorPrintService);
  readonly i18n = inject(HisHopeI18nService);
  private readonly tenantContext = inject(TenantContextService);
  private tenantLabel: string | null = null;

  readonly lots = signal<HisHopeLotDto[]>([]);
  readonly lotId = signal("");
  readonly report = signal<RecallReport | null>(null);
  readonly drills = signal<RecallDrill[]>([]);
  readonly scenario = signal("");
  readonly targetMinutes = signal(240);
  readonly busy = signal(false);
  readonly error = signal("");
  readonly shipments = computed(() => this.report()?.shipments ?? []);
  readonly selectedLot = computed(() => this.lots().find((lot) => lot.id === this.lotId()) ?? null);
  notes: Record<string, string> = {};

  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((label) => (this.tenantLabel = label));
    this.manufacturing.getLots({ limit: 100 }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (lots) => this.lots.set(lots ?? []),
      error: (e) => this.fail(e),
    });
    this.loadDrills();
  }

  loadReport(): void {
    const lotId = this.lotId();
    if (!lotId) return;
    this.busy.set(true);
    this.error.set("");
    this.recall.report(lotId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (report) => { this.report.set(report); this.busy.set(false); },
      error: (e) => this.fail(e),
    });
  }

  downloadCsv(): void {
    const report = this.report();
    if (!report) return;
    this.busy.set(true);
    this.recall.reportCsv(report.lot.lotId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = `recall-${report.lot.sku}-${report.lot.lotCode || report.lot.lotId}.csv`;
        link.click();
        URL.revokeObjectURL(url);
        this.busy.set(false);
      },
      error: (e) => this.fail(e),
    });
  }

  /**
   * Plan 2.3: prints the report on screen (the operator saves it as PDF from the print dialog).
   * The print is recorded in the audit trail first; the printout names who printed it and when.
   */
  printReport(): void {
    const report = this.report();
    if (!report || this.busy()) return;
    this.busy.set(true);
    this.error.set("");
    this.printer.logPrint({ recallLotId: report.lot.lotId }, { filters: { lotCode: report.lot.lotCode }, rowCount: recallPrintRowCount(report), truncated: false })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (log) => {
          this.busy.set(false);
          this.printer.print(buildRecallPrintDocument(this.i18n, report, log, this.tenantLabel));
        },
        error: (e) => this.fail(e, "operator.print.failed"),
      });
  }

  startDrill(): void {
    const lotId = this.lotId();
    if (!lotId) return;
    this.busy.set(true);
    this.recall.startDrill(lotId, this.scenario().trim(), this.targetMinutes() || 240).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (drill) => { this.drills.set([drill, ...this.drills()]); this.scenario.set(""); this.busy.set(false); this.loadReport(); },
      error: (e) => this.fail(e),
    });
  }

  completeDrill(drill: RecallDrill): void {
    this.busy.set(true);
    this.recall.completeDrill(drill.id, (this.notes[drill.id] ?? "").trim()).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.drills.set(this.drills().map((item) => (item.id === updated.id ? updated : item))); this.busy.set(false); },
      error: (e) => this.fail(e),
    });
  }

  elapsed(drill: RecallDrill): string {
    const minutes = Math.floor(drill.elapsedSeconds / 60);
    return minutes >= 60 ? `${Math.floor(minutes / 60)}h ${minutes % 60}m` : `${minutes}m`;
  }

  private loadDrills(): void {
    this.recall.drills().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (drills) => this.drills.set(drills ?? []),
      error: (e) => this.fail(e),
    });
  }

  private fail(error: unknown, fallbackKey = "operator.recall.loadFailed"): void {
    this.error.set(this.errors.message(error, fallbackKey));
    this.busy.set(false);
  }
}
