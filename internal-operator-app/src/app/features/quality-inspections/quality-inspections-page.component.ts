import { DatePipe, DecimalPipe } from "@angular/common";
import { EntityPickerComponent, EntityPickerSearch } from "../../core/components/entity-picker.component";
import { lotPickerLabel } from "../../core/utils/picker-labels";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Observable, forkJoin, map, shareReplay, tap } from "rxjs";
import { HisHopeLotDto, HisHopeQualityInspectionDto, HisHopeQualitySampleDto, HisHopeInspectionPlanVersionDto } from "@his-hope/frontend-foundation/contracts";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeTabsComponent,
  HisHopeWorkflowStepperComponent,
  HIS_HOPE_TAB_PANEL_IMPORTS,
  hisHopeLazyTabs,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { portalEnumLabel } from "../../core/utils/portal-label.util";
import { buildEntityWorkflowSteps, buildReferenceWorkflowSteps } from "../../core/utils/manufacturing-workflow.util";
import type { HisHopeManufacturingWorkflowEntityType } from "@his-hope/frontend-foundation/contracts";
import { RequiresPermissionDirective } from "../../core/directives/requires-permission.directive";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";
import { ExportCsvButtonComponent } from "../../core/components/export-csv-button.component";
import { PrintListButtonComponent } from "../../core/components/print-list-button.component";
import { ListPagerComponent } from "../../core/components/list-pager.component";
import { ConcurrencyConflictNoticeComponent } from "../../core/components/concurrency-conflict-notice.component";
import { isConcurrencyConflict } from "../../core/http/row-version";
import { ManufacturingPageRequest, ServerPagedList } from "../../core/utils/server-paged-list";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ExportCsvButtonComponent, PrintListButtonComponent, RequiresPermissionDirective, DatePipe, DecimalPipe, FormsModule, HisHopeActionButtonComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeStateComponent, HisHopeTabsComponent, HisHopeTranslatePipe, HisHopeWorkflowStepperComponent, HisHopeSelectComponent, ListPagerComponent, ConcurrencyConflictNoticeComponent, EntityPickerComponent, HIS_HOPE_TAB_PANEL_IMPORTS],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader [title]="'customerPortal.inspectionsTitle' | hhTranslate: 'Quality inspections'" [subtitle]="pageSubtitle" ><op-export-csv path="quality-inspections.csv" permission="manufacturing.quality.inspect" /><op-print-list list="quality-inspections" permission="manufacturing.quality.inspect" [source]="inspectionPrintSource" [filters]="{ lotId: selectedLot?.id }" [search]="inspectionList.query().search" /></hh-page-header>
      <section class="workflow-reference" [attr.data-testid]="'quality-workflow-reference-' + tabs.active()">
        <h2 class="workflow-reference__title">{{ referenceWorkflowTitle | hhTranslate: referenceWorkflowTitleFallback }}</h2>
        <hh-workflow-stepper [ariaLabel]="referenceWorkflowTitle | hhTranslate: referenceWorkflowTitleFallback" [steps]="referenceWorkflowSteps" />
      </section>
      <hh-tabs [label]="'operator.tabs.qualityInspection' | hhTranslate: 'Quality inspection sections'" [controller]="tabs"><button hhTab="record">{{ 'customerPortal.createInspection' | hhTranslate: 'Record inspection' }}</button><button hhTab="history">{{ 'customerPortal.inspectionHistory' | hhTranslate: 'Inspection history' }}</button><button hhTab="governance">{{ 'customerPortal.qualityGovernance' | hhTranslate: 'Plans & samples' }}</button></hh-tabs>
      <hh-tab-panel tab="record" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('record')) { <hh-state kind="loading" [message]="'customerPortal.loadingInspections' | hhTranslate: 'Loading quality data…'" /> } @else {
        <section class="section form-section">
          <div class="section-heading"><div><p class="eyebrow">{{ 'customerPortal.qualityGovernance' | hhTranslate: 'Quality control' }}</p><h2>{{ 'customerPortal.createInspection' | hhTranslate: 'Record inspection' }}</h2></div></div>
          <form class="inspection-form" (ngSubmit)="create()">
            <label class="wide" for="lotId">{{ 'customerPortal.inspectionLot' | hhTranslate: 'Lot' }}<op-entity-picker inputId="lotId" name="lotId" [(ngModel)]="draft.lotId" required [search]="lotSearch" [displayWith]="lotLabel" [selectedLabel]="lotLabels[draft.lotId] ?? ''" (selectedChange)="rememberLot($event)" [placeholder]="'operator.list.searchLots' | hhTranslate: 'Lot code or SKU'" /></label>
            <label for="status">{{ 'customerPortal.inspectionStatus' | hhTranslate: 'Status' }}<hh-select id="status" name="status" [(ngModel)]="draft.status"><option value="Pending">{{ 'operator.inspection.pending' | hhTranslate: 'Pending' }}</option><option value="Pass">{{ 'operator.inspection.pass' | hhTranslate: 'Pass' }}</option><option value="Fail">{{ 'operator.inspection.fail' | hhTranslate: 'Fail' }}</option></hh-select></label>
            <label>{{ 'customerPortal.moisturePercent' | hhTranslate: 'Moisture %' }}<input name="moisture" type="number" min="0" max="100" step="0.01" [(ngModel)]="draft.moisturePercent" required /></label>
            <label>{{ 'customerPortal.inspector' | hhTranslate: 'Inspector' }}<input name="inspector" [(ngModel)]="draft.inspector" required /></label>
            <label>{{ 'customerPortal.specificationReference' | hhTranslate: 'Specification reference' }}<input name="specificationReference" [(ngModel)]="draft.specificationReference" /></label>
            <label class="wide">{{ 'customerPortal.inspectionNotes' | hhTranslate: 'Notes' }}<textarea name="notes" rows="2" [(ngModel)]="draft.notes"></textarea></label>
            <div class="wide test-results"><div class="section-heading"><h3>{{ 'customerPortal.testResults' | hhTranslate: 'Test results' }}</h3><hh-action-button type="button" kind="secondary" icon="add" [label]="'customerPortal.addTestResult' | hhTranslate: 'Add test'" (pressed)="addTestResult()" /></div>@for (test of draft.results; track $index) { <div class="test-row"><input [name]="'testCode' + $index" [placeholder]="'customerPortal.testCode' | hhTranslate: 'Test code'" [(ngModel)]="test.testCode" required /><input [name]="'testName' + $index" [placeholder]="'customerPortal.testName' | hhTranslate: 'Test name'" [(ngModel)]="test.testName" required /><input [name]="'testValue' + $index" type="number" [placeholder]="'customerPortal.measuredValue' | hhTranslate: 'Measured value'" [(ngModel)]="test.measuredValue" required /><input [name]="'testUom' + $index" [placeholder]="'customerPortal.testUom' | hhTranslate: 'UOM'" [(ngModel)]="test.uom" required /><hh-select [name]="'testResult' + $index" [(ngModel)]="test.result"><option value="Pass">{{ 'operator.inspection.pass' | hhTranslate: 'Pass' }}</option><option value="Fail">{{ 'operator.inspection.fail' | hhTranslate: 'Fail' }}</option><option value="NotApplicable">{{ 'operator.inspection.notApplicable' | hhTranslate: 'N/A' }}</option></hh-select><hh-action-button kind="row" icon="close" [label]="'common.remove' | hhTranslate: 'Remove'" (pressed)="removeTestResult($index)" /></div> }</div>
            <div class="wide actions"><hh-action-button type="submit" kind="primary" icon="fact_check" [label]="'customerPortal.createInspection' | hhTranslate: 'Record inspection'" [disabled]="saving" /></div>
          </form>
          @if (actionError && !conflict) { <p class="action-error" role="alert">{{ actionError }}</p> }
        </section>
        }
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="history" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('history')) { <hh-state kind="loading" [message]="'customerPortal.loadingInspections' | hhTranslate: 'Loading quality data…'" /> } @else {
        <section class="section"><div class="section-heading"><div><p class="eyebrow">{{ 'customerPortal.inspectionHistory' | hhTranslate: 'Inspection history' }}</p><h2>{{ selectedLot?.sku ?? ('customerPortal.selectLot' | hhTranslate: 'Select a lot') }}</h2></div><op-entity-picker class="history-select" [ariaLabel]="'customerPortal.selectLot' | hhTranslate: 'Select a lot'" [ngModel]="selectedLot?.id ?? ''" [search]="lotSearch" [displayWith]="lotLabel" [selectedLabel]="selectedLot ? lotLabel(selectedLot) : ''" (selectedChange)="selectLot($event)" [placeholder]="'operator.list.searchLots' | hhTranslate: 'Lot code or SKU'" /></div>
          <op-list-pager [list]="inspectionList" [label]="'customerPortal.inspectionHistory' | hhTranslate: 'Inspection history'" [placeholder]="'operator.list.searchInspections' | hhTranslate: 'Inspector, specification, lot code or SKU'" />
          @if (inspectionList.items().length) { <div class="inspection-grid">@for (inspection of inspectionList.items(); track inspection.id) { <article class="card"><header><strong>{{ inspectionStatusLabel(inspection.status) }}</strong><span class="meta">{{ inspection.inspectedAt | date:'medium' }}</span></header><hh-workflow-stepper class="entity-workflow" [attr.data-testid]="'inspection-workflow-' + inspection.id" [ariaLabel]="'customerPortal.workflowQualityInspection' | hhTranslate: 'Quality inspection lifecycle'" [steps]="inspectionWorkflowSteps(inspection.status)" /><p>{{ inspection.moisturePercent | number:'1.0-2' }}% · {{ inspection.inspector }}</p>@if (inspection.specificationReference) { <p class="meta">{{ inspection.specificationReference }}</p> } @if (inspection.results?.length) { <ul class="test-list">@for (test of inspection.results; track test.id) { <li><strong>{{ test.testCode }}</strong> {{ test.measuredValue | number:'1.0-3' }} {{ test.uom }} · {{ testResultLabel(test.result) }}</li> }</ul> } @if (inspection.notes) { <p class="meta">{{ inspection.notes }}</p> }</article> }</div> } @else if (inspectionList.loaded() && !inspectionList.loading()) { <p class="empty">{{ 'customerPortal.noInspections' | hhTranslate: 'No inspections for this lot.' }}</p> }
        </section>
        }
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="governance" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('governance')) { <hh-state kind="loading" [message]="'customerPortal.loadingInspections' | hhTranslate: 'Loading quality data…'" /> } @else {
        <section class="section"><div class="section-heading"><div><p class="eyebrow">{{ 'customerPortal.qualityGovernance' | hhTranslate: 'Quality governance' }}</p><h2>{{ 'customerPortal.inspectionPlans' | hhTranslate: 'Inspection plan versions' }}</h2></div></div>@if (plans.length) { <div class="inspection-grid">@for (plan of plans; track plan.id) { <article class="card"><header><strong>{{ plan.planCode }} · v{{ plan.version }}</strong><span class="meta">{{ inspectionStatusLabel(plan.status) }}</span></header><hh-workflow-stepper class="entity-workflow" [attr.data-testid]="'inspection-plan-workflow-' + plan.id" [ariaLabel]="'customerPortal.workflowInspectionPlan' | hhTranslate: 'Inspection plan lifecycle'" [steps]="planWorkflowSteps(plan.status)" /><p>{{ plan.productSku }} · {{ plan.samplingMethod }} · {{ plan.samplingFrequency }}</p><p class="meta">{{ plan.acceptanceCriteria }}</p>@if (plan.status === 'Draft') { <hh-action-button kind="primary" icon="verified" [label]="'customerPortal.approvePlan' | hhTranslate: 'Approve plan'" (pressed)="approvePlan(plan)" /> }</article> }</div> } @else { <p class="empty">{{ 'customerPortal.noInspectionPlans' | hhTranslate: 'No inspection plans.' }}</p> }<div class="section-heading"><h2>{{ 'customerPortal.qualitySamples' | hhTranslate: 'Quality samples' }}</h2></div><form class="inspection-form" (ngSubmit)="createSample()"><label for="sampleInspection">{{ 'customerPortal.inspection' | hhTranslate: 'Inspection' }}<hh-select id="sampleInspection" name="sampleInspection" [(ngModel)]="sampleDraft.inspectionId" required><option value="">{{ 'customerPortal.selectInspection' | hhTranslate: 'Select inspection' }}</option>@for (inspection of inspectionList.items(); track inspection.id) { <option [value]="inspection.id">{{ inspection.id }} · {{ inspectionStatusLabel(inspection.status) }}</option> }</hh-select></label><label>{{ 'customerPortal.sampleCode' | hhTranslate: 'Sample code' }}<input name="sampleCode" [(ngModel)]="sampleDraft.sampleCode" required /></label><label>{{ 'customerPortal.collectedBy' | hhTranslate: 'Collected by' }}<input name="sampleCollectedBy" [(ngModel)]="sampleDraft.collectedBy" required /></label><label>{{ 'customerPortal.sampleLocation' | hhTranslate: 'Location' }}<input name="sampleLocation" [(ngModel)]="sampleDraft.location" /></label><div class="wide actions"><hh-action-button kind="primary" icon="science" type="submit" [label]="'customerPortal.createSample' | hhTranslate: 'Create sample'" [disabled]="sampleBusy" /></div></form><op-list-pager [list]="sampleList" [label]="'customerPortal.qualitySamples' | hhTranslate: 'Quality samples'" [placeholder]="'operator.list.searchSamples' | hhTranslate: 'Sample code, collector or lot code'" />@if (conflict) { <op-concurrency-conflict [busy]="sampleList.loading()" (reload)="reloadAfterConflict()" /> }@if (sampleList.items().length) { <div class="inspection-grid">@for (sample of sampleList.items(); track sample.id) { <article class="card"><header><strong>{{ sample.sampleCode }}</strong><span class="meta">{{ sampleDispositionLabel(sample.disposition) }}</span></header><hh-workflow-stepper class="entity-workflow" [attr.data-testid]="'quality-sample-workflow-' + sample.id" [ariaLabel]="'customerPortal.workflowQualitySample' | hhTranslate: 'Quality sample lifecycle'" [steps]="sampleWorkflowSteps(sample.disposition)" /><p>{{ sample.collectedBy }} · {{ sample.collectedAt | date:'medium' }}</p><hh-action-button opRequires="manufacturing.quality.approve" kind="secondary" icon="check_circle" [label]="'customerPortal.releaseSample' | hhTranslate: 'Release sample'" [disabled]="sample.disposition === 'Released' || sampleBusy" (pressed)="disposeSample(sample, 'Released')" /></article> }</div> } @else { <p class="empty">{{ 'customerPortal.noQualitySamples' | hhTranslate: 'No quality samples.' }}</p> }</section>
        }
      </ng-template></hh-tab-panel>
      @if (error) { <hh-state kind="error" [message]="error" (retry)="tabs.reload()" /> }
    </hh-page-layout>
  `,
    styles: [`:host{font-family:var(--font-sans)}.section{margin-bottom:var(--space-lg)}.section-heading,header{display:flex;align-items:center;justify-content:space-between;gap:var(--space-md)}.eyebrow,.meta{color:var(--text-secondary);font-size:var(--font-size-caption);margin:0}.workflow-reference{margin-bottom:var(--space-lg);padding:var(--space-md);border:1px solid var(--border-subtle);border-radius:var(--radius-md);background:var(--surface-subtle)}.workflow-reference__title{margin:0 0 var(--space-sm);font-size:var(--font-size-caption);font-weight:var(--font-weight-semibold);color:var(--text-secondary)}.entity-workflow{margin:var(--space-sm) 0;overflow-x:auto}.inspection-form{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:var(--space-md);padding:var(--space-md);background:var(--surface-muted);border-radius:var(--radius-card)}label{display:grid;gap:var(--space-2xs);color:var(--text-primary);font-size:var(--font-size-caption)}input,select,textarea{border:1px solid var(--border-subtle);border-radius:var(--radius-control);padding:var(--space-sm);background:var(--surface);color:var(--text-primary);font:inherit}.wide{grid-column:1/-1}.actions{display:flex;justify-content:flex-end;gap:var(--space-sm);flex-wrap:wrap}.history-select{min-width:min(220px,100%)}.inspection-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:var(--space-md)}.card{padding:var(--space-md);border:1px solid var(--border-subtle);border-radius:var(--radius-card);background:var(--surface);color:var(--text-primary)}.test-results{display:grid;gap:var(--space-sm)}.test-row{display:grid;grid-template-columns:1fr 1.4fr .8fr .7fr .8fr auto;gap:var(--space-xs);align-items:center}.remove-test{border:0;background:transparent;color:var(--text-secondary);font-size:1.25rem;cursor:pointer}.test-list{margin:var(--space-sm) 0 0;padding-left:1rem;color:var(--text-secondary);font-size:var(--font-size-caption)}.action-error{color:var(--color-danger)}@media(max-width:700px){.inspection-form{grid-template-columns:1fr}.wide{grid-column:auto}.section-heading{align-items:flex-start;flex-direction:column}.history-select{width:100%}.test-row{grid-template-columns:1fr 1fr}.remove-test{justify-self:start}}`],
})
export class QualityInspectionsPageComponent implements OnInit {
  private readonly confirmService = inject(OperatorConfirmService);
  private readonly api = inject(ManufacturingApiService); private readonly tenantContext = inject(TenantContextService); private readonly i18n = inject(HisHopeI18nService); private readonly errors = inject(ApiErrorMessageService); private readonly cdr = inject(ChangeDetectorRef); private readonly destroyRef = inject(DestroyRef);
  /** Lot pickers (record form, history filter): `q` over lot code and SKU, first 20 matches. */
  readonly lotSearch: EntityPickerSearch<HisHopeLotDto> = (request) => this.api.getLotsPage(request);
  readonly lotLabel = (lot: HisHopeLotDto) => lotPickerLabel(lot, this.i18n.locale(), this.lotDispositionLabel(lot.disposition));
  /** Labels of lots picked or defaulted here, so a picker keeps showing its lot whatever it last searched. */
  lotLabels: Partial<Record<string, string>> = {};
  plans: HisHopeInspectionPlanVersionDto[] = []; selectedLot: HisHopeLotDto | null = null; saving = false; sampleBusy = false; error = ""; actionError = ""; tenantLabel: string | null = null;
  /** Plan 2.5: inspections (of the selected lot, or all) and samples come a page at a time from the API, searched there (`q`). */
  /** Plan 2.4: the print reads the same inspections (of the selected lot, or all; all pages) as the table. */
  readonly inspectionPrintSource = (request: ManufacturingPageRequest) => this.api.getQualityInspectionsPage(request, { lotId: this.selectedLot?.id });
  readonly inspectionList = new ServerPagedList<HisHopeQualityInspectionDto>((request) => this.api.getQualityInspectionsPage(request, { lotId: this.selectedLot?.id }), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.inspectionsLoadFailed") });
  readonly sampleList = new ServerPagedList<HisHopeQualitySampleDto>((request) => this.api.getQualitySamplesPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.inspectionsLoadFailed") });
  /** The last sample disposition hit a sample someone else changed (409 concurrency_conflict). */
  conflict = false;
  sampleDraft = { inspectionId: "", sampleCode: "", collectedBy: "operator", location: "" };
  draft = { lotId: "", status: "Pending", moisturePercent: 0, inspector: "operator", notes: "", specificationReference: "", results: [{ testCode: "MOISTURE", testName: "Moisture", measuredValue: 0, uom: "%", result: "Pass" }] };
  /** The newest lot (page 1, one row) that the record form and the history start on; fetched once per tenant. */
  private lotContext$: Observable<void> | null = null;
  /**
   * Each tab loads on first view: Record (the default lot of its form), History (that lot's
   * inspections), Plans & samples (plan versions, samples, and the inspections its sample form
   * offers). The lot pickers search the server. `?tab=` deep-links a tab.
   */
  readonly tabs = hisHopeLazyTabs<"record" | "history" | "governance">({
    tabs: ["record", "history", "governance"],
    resetOn: this.tenantContext.activeTenantKey$,
    loaders: {
      record: () => this.loadTab(this.lotContext()),
      history: () => this.loadTab(this.lotContext().pipe(tap(() => this.inspectionList.reset()))),
      governance: () => { this.conflict = false; this.sampleList.load(); return this.loadTab(forkJoin([this.lotContext(), this.api.getInspectionPlanVersions()]).pipe(tap(([, plans]) => { this.plans = plans ?? []; this.inspectionList.reset(); }))); },
    },
  });
  get pageSubtitle(): string { this.i18n.locale(); return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", { tenant: this.tenantLabel ?? "—" }); }
  get referenceWorkflowEntityType(): HisHopeManufacturingWorkflowEntityType {
    return this.tabs.active() === "governance" ? "inspection-plan" : "quality-inspection";
  }
  get referenceWorkflowTitle(): string {
    return this.referenceWorkflowEntityType === "inspection-plan"
      ? "customerPortal.workflowInspectionPlan"
      : "customerPortal.workflowQualityInspection";
  }
  get referenceWorkflowTitleFallback(): string {
    return this.referenceWorkflowEntityType === "inspection-plan"
      ? "Inspection plan lifecycle"
      : "Quality inspection lifecycle";
  }
  get referenceWorkflowSteps() { return buildReferenceWorkflowSteps(this.i18n, this.referenceWorkflowEntityType); }
  inspectionWorkflowSteps(status: string) { return buildEntityWorkflowSteps(this.i18n, "quality-inspection", status); }
  planWorkflowSteps(status: string) { return buildEntityWorkflowSteps(this.i18n, "inspection-plan", status); }
  sampleWorkflowSteps(disposition: string) { return buildEntityWorkflowSteps(this.i18n, "quality-sample", disposition); }
  inspectionStatusLabel(status: string): string { return portalEnumLabel(this.i18n, "qualityInspectionStatus", status); }
  sampleDispositionLabel(disposition: string): string { return portalEnumLabel(this.i18n, "qualitySampleDisposition", disposition); }
  testResultLabel(result: string): string { return portalEnumLabel(this.i18n, "qualityTestResult", result); }
  lotDispositionLabel(disposition: string): string { return portalEnumLabel(this.i18n, "disposition", disposition); }
  ngOnInit(): void { this.tenantContext.activeTenantLabel$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((label) => { this.tenantLabel = label; this.cdr.markForCheck(); }); this.tenantContext.activeTenantKey$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.lotContext$ = null); this.tabs.start(); }
  /** The newest lot, once per tenant: the history starts on it (page 1, one row); the pickers search all lots on the server. */
  private lotContext(): Observable<void> {
    this.lotContext$ ??= this.api.getLotsPage({ page: 1, pageSize: 1 }).pipe(tap({ next: (page) => { this.lotLabels = {}; const first = page.items[0] ?? null; this.rememberLot(first); this.selectedLot = first; this.draft.lotId = first?.id ?? ""; }, error: () => this.lotContext$ = null }), map(() => undefined), shareReplay({ bufferSize: 1, refCount: false }));
    return this.lotContext$;
  }
  /** One tab's requests: clears the page error, and shows it (with retry) when they fail. */
  private loadTab<T>(request: Observable<T>): Observable<T> {
    this.error = "";
    return request.pipe(tap({ next: () => this.cdr.markForCheck(), error: (error) => { this.error = this.errors.message(error, "customerPortal.inspectionsLoadFailed"); this.cdr.markForCheck(); } }));
  }
  /** Picks the lot whose inspections the history shows (none: every lot's), from page 1. */
  selectLot(lot: HisHopeLotDto | null): void { this.rememberLot(lot); this.selectedLot = lot; this.draft.lotId = lot?.id ?? ""; this.inspectionList.reset(); this.cdr.markForCheck(); }
  rememberLot(lot: HisHopeLotDto | null): void { if (lot) this.lotLabels = { ...this.lotLabels, [lot.id]: this.lotLabel(lot) }; }
  /** Re-fetches the samples so the user sees the version someone else saved, then decides again. */
  reloadAfterConflict(): void { this.conflict = false; this.actionError = ""; this.sampleList.load(); }
  approvePlan(plan: HisHopeInspectionPlanVersionDto): void { this.api.updateInspectionPlanStatus(plan.id, "Approved").pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (updated) => { this.plans = this.plans.map((item) => item.id === updated.id ? updated : item); this.cdr.markForCheck(); }, error: (error) => { this.actionError = this.errors.message(error, "customerPortal.inspectionSaveFailed"); this.cdr.markForCheck(); } }); }
  createSample(): void { const draft = this.sampleDraft; if (!draft.inspectionId || !draft.sampleCode.trim() || !draft.collectedBy.trim()) return; this.sampleBusy = true; this.api.createQualitySample({ inspectionId: draft.inspectionId, sampleCode: draft.sampleCode.trim(), collectedBy: draft.collectedBy.trim(), location: draft.location.trim() || undefined }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.sampleList.load(); this.sampleBusy = false; this.cdr.markForCheck(); }, error: (error) => { this.actionError = this.errors.message(error, "customerPortal.inspectionSaveFailed"); this.sampleBusy = false; this.cdr.markForCheck(); } }); }
  async disposeSample(sample: HisHopeQualitySampleDto, disposition: string): Promise<void> { if (!(await this.confirmService.confirmAction("sampleDisposition"))) return; this.sampleBusy = true; this.conflict = false; this.api.updateQualitySampleDisposition(sample.id, disposition, "operator", undefined, sample).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (updated) => { this.sampleList.replace(updated); this.sampleBusy = false; this.cdr.markForCheck(); }, error: (error) => { this.conflict = isConcurrencyConflict(error); this.actionError = this.errors.message(error, "customerPortal.inspectionSaveFailed"); this.sampleBusy = false; this.cdr.markForCheck(); } }); }
  addTestResult(): void { this.draft.results.push({ testCode: "", testName: "", measuredValue: 0, uom: "", result: "Pass" }); this.cdr.markForCheck(); }
  removeTestResult(index: number): void { if (this.draft.results.length > 1) this.draft.results.splice(index, 1); this.cdr.markForCheck(); }
  create(): void { if (!this.draft.lotId || !this.draft.inspector.trim() || this.draft.moisturePercent < 0 || this.draft.moisturePercent > 100 || this.draft.results.some((test) => !test.testCode.trim() || !test.testName.trim() || !test.uom.trim())) { this.actionError = this.i18n.t("customerPortal.inspectionFormInvalid", "Lot, inspector, moisture and complete test results are required."); return; } const tenantKey = this.tenantContext.getActiveTenantKey(); if (!tenantKey) { this.actionError = this.i18n.t("customerPortal.tenantRequired", "Select a tenant first."); return; } this.saving = true; this.actionError = ""; this.api.createQualityInspection({ lotId: this.draft.lotId, status: this.draft.status, moisturePercent: this.draft.moisturePercent, inspector: this.draft.inspector.trim(), notes: this.draft.notes.trim() || undefined, specificationReference: this.draft.specificationReference.trim() || undefined, results: this.draft.results }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { if (this.inspectionList.loaded()) this.inspectionList.load(); this.saving = false; this.cdr.markForCheck(); }, error: (error) => { this.actionError = this.errors.message(error, "customerPortal.inspectionSaveFailed"); this.saving = false; this.cdr.markForCheck(); } }); }
}
