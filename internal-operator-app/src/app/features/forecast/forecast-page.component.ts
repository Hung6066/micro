import { DatePipe, DecimalPipe } from "@angular/common";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Observable, of, switchMap, tap } from "rxjs";
import { HisHopeSalesForecastDto, HisHopeSalesForecastMaterialRequirementDto } from "@his-hope/frontend-foundation/contracts";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeTabsComponent,
  HIS_HOPE_TAB_PANEL_IMPORTS,
  HisHopeLazyTabs,
  hisHopeLazyTabs,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { portalEnumLabel } from "../../core/utils/portal-label.util";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, DecimalPipe, FormsModule, HisHopeActionButtonComponent, HisHopeDataTableCellDirective, HisHopeDataTableComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeStateComponent, HisHopeTabsComponent, HisHopeTranslatePipe, HIS_HOPE_TAB_PANEL_IMPORTS],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader [title]="'customerPortal.forecastTitle' | hhTranslate: 'Sales forecast & planning'" [subtitle]="pageSubtitle" />
      <hh-tabs [label]="'operator.tabs.forecast' | hhTranslate: 'Forecast sections'" [controller]="tabs"><button hhTab="create">{{ 'customerPortal.createForecast' | hhTranslate: 'Create forecast' }}</button><button hhTab="list">{{ 'customerPortal.forecast' | hhTranslate: 'Forecasts' }}</button><button hhTab="requirements">{{ 'customerPortal.materialPlanning' | hhTranslate: 'Material planning' }}</button></hh-tabs>
      <hh-tab-panel tab="create" [for]="tabs"><ng-template hhTabPanelContent>
        <section class="section form-section">
          <div class="section-heading"><div><p class="eyebrow">{{ 'customerPortal.forecastGovernance' | hhTranslate: 'Demand planning' }}</p><h2>{{ 'customerPortal.createForecast' | hhTranslate: 'Create forecast' }}</h2></div></div>
          <form class="forecast-form" (ngSubmit)="create()">
            <label>{{ 'customerPortal.productSku' | hhTranslate: 'Product SKU' }}<input name="sku" [(ngModel)]="draft.productSku" required /></label>
            <label>{{ 'customerPortal.forecastQuantity' | hhTranslate: 'Quantity' }}<input name="quantity" type="number" min="0.001" step="0.001" [(ngModel)]="draft.quantity" required /></label>
            <label>{{ 'customerPortal.forecastUom' | hhTranslate: 'UOM' }}<input name="uom" [(ngModel)]="draft.uom" required /></label>
            <label>{{ 'customerPortal.forecastStart' | hhTranslate: 'Period start' }}<input name="periodStart" type="date" [(ngModel)]="draft.periodStart" required /></label>
            <label>{{ 'customerPortal.forecastEnd' | hhTranslate: 'Period end' }}<input name="periodEnd" type="date" [(ngModel)]="draft.periodEnd" required /></label>
            <label>{{ 'customerPortal.forecastSource' | hhTranslate: 'Source' }}<input name="source" [(ngModel)]="draft.source" required /></label>
            <div class="wide actions"><hh-action-button type="submit" kind="primary" icon="add_chart" [label]="'customerPortal.createForecast' | hhTranslate: 'Create forecast'" [disabled]="saving" /></div>
          </form>
          @if (actionError) { <p class="action-error" role="alert">{{ actionError }}</p> }
        </section>
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="list" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('list')) { <hh-state kind="loading" [message]="'customerPortal.loadingForecasts' | hhTranslate: 'Loading forecasts…'" /> }
        @else if (error) { <hh-state kind="error" [message]="error" (retry)="tabs.reload('list')" /> }
        @else {
        @if (actionError) { <p class="action-error" role="alert">{{ actionError }}</p> }
        <section class="section forecast-grid">
          @for (forecast of forecasts; track forecast.id) {
            <article class="card"><header><div><strong>{{ forecast.productSku }}</strong><p class="meta">{{ forecast.periodStart | date:'mediumDate' }} – {{ forecast.periodEnd | date:'mediumDate' }}</p></div><span class="version">v{{ forecast.version }}</span></header><p class="quantity">{{ forecast.quantity | number:'1.0-3' }} {{ forecast.uom }}</p><p class="meta">{{ forecastSourceLabel(forecast.source) }} · {{ forecast.actor }}</p><footer><hh-action-button kind="secondary" icon="calculate" [label]="'customerPortal.calculateRequirements' | hhTranslate: 'Calculate materials'" [disabled]="saving" (pressed)="calculate(forecast)" /></footer></article>
          } @empty { <p class="empty">{{ 'customerPortal.noForecasts' | hhTranslate: 'No forecasts for the selected tenant.' }}</p> }
        </section>
        }
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="requirements" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('requirements')) { <hh-state kind="loading" [message]="'customerPortal.loadingForecasts' | hhTranslate: 'Loading forecasts…'" /> }
        @else if (error) { <hh-state kind="error" [message]="error" (retry)="tabs.reload('requirements')" /> }
        @if (actionError) { <p class="action-error" role="alert">{{ actionError }}</p> }
        @if (selectedForecast) { <section class="section requirements"><div class="section-heading"><div><p class="eyebrow">{{ 'customerPortal.materialPlanning' | hhTranslate: 'Material planning' }}</p><h2>{{ selectedForecast.productSku }}</h2></div></div><hh-data-table [label]="'customerPortal.materialPlanning' | hhTranslate: 'Material planning'" [columns]="requirementColumns" [rows]="requirementRows" [loading]="false" [empty]="!requirements.length" [emptyMessage]="'customerPortal.noRequirements' | hhTranslate: 'No material requirements found.'" mode="client" [mobilePresentation]="'list'"><ng-template hhDataTableCell="requiredQuantity" let-row>{{ row.requiredQuantity | number:'1.0-3' }} {{ row.uom }}</ng-template><ng-template hhDataTableCell="availableQuantity" let-row>{{ row.availableQuantity | number:'1.0-3' }}</ng-template><ng-template hhDataTableCell="shortageQuantity" let-row><span class="shortage">{{ row.shortageQuantity | number:'1.0-3' }}</span></ng-template></hh-data-table></section> }
      </ng-template></hh-tab-panel>
    </hh-page-layout>
  `,
  styles: [`:host{font-family:var(--font-sans)}.section{margin-bottom:var(--space-lg)}.section-heading,header,footer{display:flex;align-items:center;justify-content:space-between;gap:var(--space-md)}.eyebrow,.meta{color:var(--text-secondary);font-size:var(--font-size-caption);margin:0}.forecast-form{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:var(--space-md);padding:var(--space-md);background:var(--surface-muted);border-radius:var(--radius-card)}label{display:grid;gap:var(--space-2xs);color:var(--text-primary);font-size:var(--font-size-caption)}input{border:1px solid var(--border-subtle);border-radius:var(--radius-control);padding:var(--space-sm);background:var(--surface);color:var(--text-primary);font:inherit}.wide{grid-column:1/-1}.actions{display:flex;justify-content:flex-end;gap:var(--space-sm);flex-wrap:wrap}.forecast-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:var(--space-md)}.card{padding:var(--space-md);border:1px solid var(--border-subtle);border-radius:var(--radius-card);background:var(--surface);color:var(--text-primary)}.version{padding:var(--space-2xs) var(--space-sm);border-radius:var(--radius-badge);background:var(--surface-muted)}.quantity{font-size:var(--font-size-title);font-weight:700}.action-error,.shortage{color:var(--color-danger)}@media(max-width:700px){.forecast-form{grid-template-columns:1fr}.wide{grid-column:auto}}`],
})
export class ForecastPageComponent implements OnInit {
  private readonly api = inject(ManufacturingApiService); private readonly tenantContext = inject(TenantContextService); private readonly i18n = inject(HisHopeI18nService); private readonly errors = inject(ApiErrorMessageService); private readonly cdr = inject(ChangeDetectorRef); private readonly destroyRef = inject(DestroyRef);
  forecasts: HisHopeSalesForecastDto[] = []; requirements: HisHopeSalesForecastMaterialRequirementDto[] = []; selectedForecast: HisHopeSalesForecastDto | null = null; saving = false; error = ""; actionError = ""; tenantLabel: string | null = null;
  /**
   * Create forecast needs no data. Forecasts loads the forecast list on first view. Material planning
   * shows the requirements of the forecast last calculated, or calculates the first forecast
   * (loading the list first if the Forecasts tab was not opened).
   */
  readonly tabs: HisHopeLazyTabs<"create" | "list" | "requirements"> = hisHopeLazyTabs<"create" | "list" | "requirements">({
    tabs: ["create", "list", "requirements"],
    resetOn: this.tenantContext.activeTenantKey$.pipe(tap(() => { this.forecasts = []; this.selectedForecast = null; this.requirements = []; this.error = ""; this.actionError = ""; })),
    loaders: {
      list: () => this.loadForecasts(),
      requirements: () => this.selectedForecast ? undefined : (this.tabs.isLoaded("list") ? of(this.forecasts) : this.loadForecasts()).pipe(switchMap((items) => items[0] ? this.loadRequirements(items[0]) : of(null))),
    },
  });
  draft = { productSku: "", periodStart: new Date().toISOString().slice(0, 10), periodEnd: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10), quantity: 100, uom: "kg", source: "sales", actor: "planner", version: 1 };
  get requirementColumns(): HisHopeDataTableColumn[] { return [{ key: "materialSku", label: this.i18n.t("customerPortal.materialSku", "Material"), sortable: true }, { key: "requiredQuantity", label: this.i18n.t("customerPortal.requiredQuantity", "Required"), sortable: true }, { key: "availableQuantity", label: this.i18n.t("customerPortal.availableQuantity", "Available"), sortable: true }, { key: "shortageQuantity", label: this.i18n.t("customerPortal.shortageQuantity", "Shortage"), sortable: true }]; }
  get requirementRows(): Record<string, unknown>[] { return this.requirements as unknown as Record<string, unknown>[]; }
  get pageSubtitle(): string { this.i18n.locale(); return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", { tenant: this.tenantLabel ?? "—" }); }
  forecastSourceLabel(source: string): string { return portalEnumLabel(this.i18n, "forecastSource", source); }
  ngOnInit(): void { this.tenantContext.activeTenantLabel$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((label) => { this.tenantLabel = label; this.cdr.markForCheck(); }); this.tabs.start(); }
  private loadForecasts(): Observable<HisHopeSalesForecastDto[]> { this.error = ""; return this.api.getSalesForecasts().pipe(tap({ next: (items) => { this.forecasts = items ?? []; this.cdr.markForCheck(); }, error: (error) => { this.error = this.errors.message(error, "customerPortal.forecastsLoadFailed"); this.cdr.markForCheck(); } })); }
  private loadRequirements(forecast: HisHopeSalesForecastDto): Observable<HisHopeSalesForecastMaterialRequirementDto[]> { this.actionError = ""; return this.api.getSalesForecastMaterialRequirements(forecast.id).pipe(tap({ next: (items) => { this.selectedForecast = forecast; this.requirements = items ?? []; this.cdr.markForCheck(); }, error: (error) => { this.actionError = this.errors.message(error, "customerPortal.requirementsLoadFailed"); this.cdr.markForCheck(); } })); }
  create(): void { if (!this.draft.productSku.trim() || !this.draft.uom.trim() || !this.draft.source.trim() || this.draft.quantity <= 0 || !this.draft.periodStart || !this.draft.periodEnd || this.draft.periodStart > this.draft.periodEnd) { this.actionError = this.i18n.t("customerPortal.forecastFormInvalid", "SKU, dates, quantity and UOM are required."); return; } this.saving = true; this.actionError = ""; this.api.createSalesForecast({ ...this.draft, productSku: this.draft.productSku.trim(), uom: this.draft.uom.trim(), source: this.draft.source.trim() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.tabs.reload("list"); this.saving = false; this.cdr.markForCheck(); }, error: (error) => { this.actionError = this.errors.message(error, "customerPortal.forecastSaveFailed"); this.saving = false; this.cdr.markForCheck(); } }); }
  calculate(forecast: HisHopeSalesForecastDto): void { this.saving = true; this.loadRequirements(forecast).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.saving = false; this.cdr.markForCheck(); }, error: () => { this.saving = false; this.cdr.markForCheck(); } }); }
}
