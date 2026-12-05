import { DatePipe, DecimalPipe, NgTemplateOutlet } from "@angular/common";
import { FormsModule } from "@angular/forms";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Observable, tap } from "rxjs";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeTabsComponent,
  HisHopeWorkflowStepperComponent,
  HIS_HOPE_TAB_PANEL_IMPORTS,
  hisHopeLazyTabs,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  buildManufacturingWorkflowRenderModel,
  buildManufacturingWorkflowSteps,
} from "@his-hope/frontend-foundation/domain";
import type { HisHopeWorkflowStepRenderModel } from "@his-hope/frontend-foundation/contracts";
import {
  HisHopeProductionBatchDto,
  HisHopeOperationExecutionDto,
  HisHopeProductionOrderDto,
  HisHopeLotDto,
  HisHopeRecipeDto,
  HisHopeManufacturingMachineDto,
  HisHopeProductionBatchCostDto,
} from "@his-hope/frontend-foundation/contracts";
import { EntityStatusHistoryPanelComponent } from "../../core/components/entity-status-history-panel.component";
import { EntityCrossWorkflowPanelComponent } from "../../core/components/entity-cross-workflow-panel.component";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import { portalEnumLabel } from "../../core/utils/portal-label.util";
import { RequiresPermissionDirective } from "../../core/directives/requires-permission.directive";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";
import { ExportCsvButtonComponent } from "../../core/components/export-csv-button.component";
import { PrintListButtonComponent } from "../../core/components/print-list-button.component";
import { ListPagerComponent } from "../../core/components/list-pager.component";
import { EntityPickerComponent, EntityPickerSearch } from "../../core/components/entity-picker.component";
import { lotPickerLabel, productionOrderPickerLabel } from "../../core/utils/picker-labels";
import { ConcurrencyConflictNoticeComponent } from "../../core/components/concurrency-conflict-notice.component";
import { isConcurrencyConflict } from "../../core/http/row-version";
import { ManufacturingPageRequest, ServerPagedList } from "../../core/utils/server-paged-list";

type ProductionTab = "orders" | "batches" | "operations" | "recipes";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ExportCsvButtonComponent, PrintListButtonComponent, RequiresPermissionDirective, 
    DatePipe,
    DecimalPipe,
    FormsModule,
    HisHopeActionButtonComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTabsComponent,
    HisHopeTranslatePipe,
    HisHopeWorkflowStepperComponent,
    EntityStatusHistoryPanelComponent,
    EntityCrossWorkflowPanelComponent,
    HisHopeSelectComponent,
    EntityPickerComponent,
    ListPagerComponent,
    ConcurrencyConflictNoticeComponent,
    NgTemplateOutlet,
    HIS_HOPE_TAB_PANEL_IMPORTS,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'customerPortal.productionTitle' | hhTranslate: 'Production'"
        [subtitle]="pageSubtitle"
      >@if (tabs.active() === "batches") {<op-export-csv path="production-batches.csv" permission="manufacturing.production.execute" /><op-print-list list="production-batches" permission="manufacturing.production.execute" [source]="batchPrintSource" [search]="batchList.query().search" />} @else {<op-export-csv path="production-orders.csv" permission="manufacturing.production.execute" /><op-print-list list="production-orders" permission="manufacturing.production.execute" [source]="orderPrintSource" [search]="orderList.query().search" />}</hh-page-header>
      <section class="workflow-reference" [attr.data-testid]="'production-workflow-reference'">
        <h2 class="workflow-reference__title">
          {{
            tabs.active() === "batches"
              ? ("customerPortal.workflowProductionBatch" | hhTranslate: "Production batch lifecycle")
              : ("customerPortal.workflowProductionOrder" | hhTranslate: "Production order lifecycle")
          }}
        </h2>
        <hh-workflow-stepper
          [ariaLabel]="
            tabs.active() === 'batches'
              ? ('customerPortal.workflowProductionBatch' | hhTranslate: 'Production batch lifecycle')
              : ('customerPortal.workflowProductionOrder' | hhTranslate: 'Production order lifecycle')
          "
          [steps]="referenceWorkflowSteps"
        />
      </section>
      <hh-tabs [label]="'operator.tabs.production' | hhTranslate: 'Production sections'" [controller]="tabs"><button hhTab="orders">{{ 'customerPortal.productionOrders' | hhTranslate: 'Production orders' }}</button><button hhTab="batches">{{ 'customerPortal.productionBatches' | hhTranslate: 'Production batches' }}</button><button hhTab="operations">{{ 'customerPortal.operations' | hhTranslate: 'Operations' }}</button><button hhTab="recipes">{{ 'customerPortal.recipes' | hhTranslate: 'Recipes' }}</button></hh-tabs>
      @if (conflict) { <op-concurrency-conflict [busy]="orderList.loading() || batchList.loading()" (reload)="reloadAfterConflict()" /> }
      <hh-tab-panel tab="orders" [for]="tabs"><ng-template hhTabPanelContent>
        <section class="section create-order-panel">
          <h2>{{ "customerPortal.createProductionOrder" | hhTranslate: "Create production order" }}</h2>
          <form class="order-entry" (ngSubmit)="createProductionOrder()">
            <label>{{ "customerPortal.orderNumber" | hhTranslate: "Order number" }}<input name="orderNumber" [(ngModel)]="productionOrderDraft.orderNumber" required /></label>
            <label>{{ "customerPortal.productSku" | hhTranslate: "Product SKU" }}<input name="productSku" [(ngModel)]="productionOrderDraft.productSku" required /></label>
            <label for="recipeId">{{ "customerPortal.recipe" | hhTranslate: "Recipe" }}
              <hh-select id="recipeId" name="recipeId" [(ngModel)]="productionOrderDraft.recipeId" required>
                <option value="">{{ "customerPortal.selectRecipe" | hhTranslate: "Select recipe" }}</option>
                @for (recipe of recipes; track recipe.id) { <option [value]="recipe.id">{{ recipe.productSku }} · v{{ recipe.version }} · {{ recipe.processStep }}</option> }
              </hh-select>
            </label>
            <label>{{ "customerPortal.targetQuantity" | hhTranslate: "Target quantity" }}<input name="targetQuantity" type="number" min="0.001" step="0.001" [(ngModel)]="productionOrderDraft.targetQuantity" required /></label>
            <label>{{ "customerPortal.outputUom" | hhTranslate: "Output UOM" }}<input name="outputUom" [(ngModel)]="productionOrderDraft.outputUom" required /></label>
            <div class="review-actions"><hh-action-button kind="primary" icon="add_task" type="submit" [label]="'customerPortal.createProductionOrder' | hhTranslate: 'Create production order'" [disabled]="productionOrderBusy" /></div>
          </form>
          @if (productionOrderError && !conflict) { <p class="review-error" role="alert">{{ productionOrderError }}</p> }
        </section>
        <section class="section">
          <h2>{{ "customerPortal.productionOrders" | hhTranslate: "Production orders" }}</h2>
          <op-list-pager [list]="orderList" [label]="'customerPortal.productionOrders' | hhTranslate: 'Production orders'" [placeholder]="'operator.list.searchProductionOrders' | hhTranslate: 'Order number or SKU'" />
          @if (!orderList.items().length) {
            @if (orderList.loaded() && !orderList.loading()) { <p class="empty">{{ "customerPortal.noProductionOrders" | hhTranslate: "No production orders." }}</p> }
          } @else {
            <div class="cards">
              @for (order of orderList.items(); track order.id) {
                <article class="card">
                  <header>
                    <strong>{{ order.orderNumber }}</strong>
                    <span class="status">{{ productionOrderStatusLabel(order.status) }}</span>
                  </header>
                  <hh-workflow-stepper
                    class="entity-workflow"
                    [attr.data-testid]="'production-order-workflow-' + order.id"
                    [ariaLabel]="'customerPortal.workflowProductionOrder' | hhTranslate: 'Production order lifecycle'"
                    [steps]="orderWorkflowSteps(order.status)"
                  />
                  <p>
                    {{ order.productSku }} ·
                    {{ order.targetQuantity | number: "1.0-2" }}
                    {{ order.outputUom }}
                  </p>
                  <p class="meta">
                    {{
                      "customerPortal.productionCreatedAt"
                        | hhTranslate
                          : "Created {{date}}"
                          : { date: (order.createdAt | date: "medium") ?? "" }
                    }}
                  </p>
                  @if (order.status === "Planned") {
                    <hh-action-button opRequires="manufacturing.production.plan"
                      kind="secondary"
                      icon="publish"
                      [label]="'customerPortal.releaseOrder' | hhTranslate: 'Release'"
                      (pressed)="releaseOrder(order)"
                    />
                    <hh-action-button kind="secondary" icon="cancel" [label]="'customerPortal.cancelOrder' | hhTranslate: 'Cancel order'" (pressed)="cancelOrder(order)" />
                  }
                </article>
              }
            </div>
          }
        </section>
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="batches" [for]="tabs"><ng-template hhTabPanelContent>
        <section class="section create-order-panel">
          <h2>{{ "customerPortal.createProductionBatch" | hhTranslate: "Create production batch" }}</h2>
          <form class="order-entry" (ngSubmit)="createProductionBatch()">
            <label for="productionOrderId">{{ "customerPortal.productionOrder" | hhTranslate: "Production order" }}
              <op-entity-picker inputId="productionOrderId" name="productionOrderId" [(ngModel)]="productionBatchDraft.productionOrderId" required
                [search]="releasedOrderSearch" [displayWith]="orderLabel"
                [placeholder]="'customerPortal.selectProductionOrder' | hhTranslate: 'Select released order'" />
            </label>
            <label>{{ "customerPortal.batchNumber" | hhTranslate: "Batch number" }}<input name="batchNumber" [(ngModel)]="productionBatchDraft.batchNumber" required /></label>
            <label>{{ "customerPortal.plannedQuantity" | hhTranslate: "Planned quantity" }}<input name="plannedQuantity" type="number" min="0.001" step="0.001" [(ngModel)]="productionBatchDraft.plannedQuantity" required /></label>
            <label for="machineId">{{ "customerPortal.machine" | hhTranslate: "Machine (optional)" }}
              <hh-select id="machineId" name="machineId" [(ngModel)]="productionBatchDraft.machineId">
                <option value="">{{ "customerPortal.noMachine" | hhTranslate: "No machine" }}</option>
                @for (machine of machines; track machine.id) { <option [value]="machine.id">{{ machine.code }} · {{ machine.name }}</option> }
              </hh-select>
            </label>
            <label for="inputLotId">{{ "customerPortal.inputLot" | hhTranslate: "Input lot" }}
              <op-entity-picker inputId="inputLotId" name="inputLotId" [(ngModel)]="productionBatchDraft.inputLotId" required
                [search]="releasedLotSearch" [displayWith]="lotLabel"
                [placeholder]="'customerPortal.selectInputLot' | hhTranslate: 'Select released lot'" />
            </label>
            <label>{{ "customerPortal.inputQuantity" | hhTranslate: "Input quantity" }}<input name="inputQuantity" type="number" min="0.001" step="0.001" [(ngModel)]="productionBatchDraft.inputQuantity" required /></label>
            <div class="review-actions"><hh-action-button kind="primary" icon="precision_manufacturing" type="submit" [label]="'customerPortal.createProductionBatch' | hhTranslate: 'Create production batch'" [disabled]="productionBatchBusy" /></div>
          </form>
          @if (productionBatchError) { <p class="review-error" role="alert">{{ productionBatchError }}</p> }
        </section>
        <ng-container [ngTemplateOutlet]="batchListSection" />
      </ng-template></hh-tab-panel>
      <hh-tab-panel tab="operations" [for]="tabs"><ng-template hhTabPanelContent>
        <ng-container [ngTemplateOutlet]="batchListSection" />
      </ng-template></hh-tab-panel>
      <!-- The Recipes tab has no panel content on this page (recipes are managed on the Recipes page). -->
      <hh-tab-panel tab="recipes" [for]="tabs"><ng-template hhTabPanelContent></ng-template></hh-tab-panel>
      <!-- The batch list, shown in both the Production batches and Operations tabs. -->
      <ng-template #batchListSection>
        <section class="section">
          <h2>{{ "customerPortal.productionBatches" | hhTranslate: "Production batches" }}</h2>
          <op-list-pager [list]="batchList" [label]="'customerPortal.productionBatches' | hhTranslate: 'Production batches'" [placeholder]="'operator.list.searchProductionBatches' | hhTranslate: 'Batch number, order number or SKU'" />
          @if (!batchList.items().length) {
            @if (batchList.loaded() && !batchList.loading()) { <p class="empty">{{ "customerPortal.noProductionBatches" | hhTranslate: "No production batches." }}</p> }
          } @else {
            <div class="cards">
              @for (batch of batchList.items(); track batch.id) {
                <article class="card">
                  <header>
                    <strong>{{ batch.batchNumber }}</strong>
                    <span class="status">{{ productionBatchStatusLabel(batch.status) }}</span>
                  </header>
                  <hh-workflow-stepper
                    class="entity-workflow"
                    [attr.data-testid]="'production-batch-workflow-' + batch.id"
                    [ariaLabel]="'customerPortal.workflowProductionBatch' | hhTranslate: 'Production batch lifecycle'"
                    [steps]="batchWorkflowSteps(batch.status)"
                  />
                  <app-entity-status-history-panel
                    [entityId]="batch.id"
                    [loadHistory]="loadBatchStatusHistory"
                    [statusLabel]="batchStatusLabelFn"
                  />
                  <app-entity-cross-workflow-panel
                    entityType="production-batch"
                    [entityId]="batch.id"
                    [loadTrace]="loadCrossEntityWorkflow"
                  />
                  <p>
                    {{
                      "customerPortal.productionPlannedActual"
                        | hhTranslate
                          : "Planned {{planned}} · Actual {{actual}}"
                          : {
                              planned: (batch.plannedQuantity | number: "1.0-2") ?? "",
                              actual: (batch.actualOutputQuantity | number: "1.0-2") ?? "",
                            }
                    }}
                  </p>
                  <p class="meta">
                    {{
                      "customerPortal.productionCreatedAt"
                        | hhTranslate
                          : "Created {{date}}"
                          : { date: (batch.createdAt | date: "medium") ?? "" }
                    }}
                  </p>
                  <div class="batch-cost">
                    @if (batchCosts[batch.id]; as cost) {
                      <span>{{ "customerPortal.batchCost" | hhTranslate: "Cost {{total}} {{currency}} · {{unit}}/output unit" : { total: (cost.totalCost | number: "1.0-2") ?? "", currency: cost.currency, unit: (cost.costPerOutputUnit | number: "1.0-2") ?? "" } }}</span>
                    } @else {
                      <span class="meta">{{ "customerPortal.batchCostMissing" | hhTranslate: "No cost calculated" }}</span>
                    }
                    <hh-action-button kind="row" icon="calculate" [label]="'customerPortal.calculateBatchCost' | hhTranslate: 'Calculate cost'" (pressed)="calculateBatchCost(batch)" [disabled]="costActionId === batch.id" />
                  </div>
                  @if (batch.status === "Created") {
                    <hh-action-button opRequires="manufacturing.production.execute"
                      kind="secondary"
                      icon="play_arrow"
                      [label]="'customerPortal.startBatch' | hhTranslate: 'Start batch'"
                      (pressed)="startBatch(batch)"
                    />
                    <hh-action-button kind="secondary" icon="cancel" [label]="'customerPortal.cancelBatch' | hhTranslate: 'Cancel batch'" [disabled]="batchActionId === batch.id" (pressed)="cancelBatch(batch)" />
                  }
                  @if (batch.status === "Started") {
                    <hh-action-button opRequires="manufacturing.production.execute" kind="secondary" icon="pause" [label]="'customerPortal.pauseBatch' | hhTranslate: 'Pause batch'" [disabled]="batchActionId === batch.id" (pressed)="transitionBatch(batch, 'pause')" />
                    <hh-action-button opRequires="manufacturing.production.execute" kind="primary" icon="check_circle" [label]="'customerPortal.completeBatch' | hhTranslate: 'Complete batch'" [disabled]="batchActionId === batch.id" (pressed)="transitionBatch(batch, 'complete')" />
                  }
                  @if (batch.status === "Paused") {
                    <hh-action-button opRequires="manufacturing.production.execute" kind="secondary" icon="play_arrow" [label]="'customerPortal.resumeBatch' | hhTranslate: 'Resume batch'" [disabled]="batchActionId === batch.id" (pressed)="transitionBatch(batch, 'resume')" />
                    <hh-action-button opRequires="manufacturing.production.execute" kind="primary" icon="check_circle" [label]="'customerPortal.completeBatch' | hhTranslate: 'Complete batch'" [disabled]="batchActionId === batch.id" (pressed)="transitionBatch(batch, 'complete')" />
                  }
                  @if (batch.status === "Started" && operationBatchId !== batch.id) {
                    <hh-action-button opRequires="manufacturing.production.execute" kind="secondary" icon="add_chart" [label]="'customerPortal.recordOperation' | hhTranslate: 'Record operation'" (pressed)="startOperationEntry(batch)" />
                  }
                  @if (batchActionError && batchActionId === batch.id && !conflict) { <p class="review-error" role="alert">{{ batchActionError }}</p> }
                  @if (operationBatchId === batch.id) {
                    <form class="operation-entry" (ngSubmit)="recordOperation(batch)">
                      <label>{{ "customerPortal.operationSequence" | hhTranslate: "Sequence" }}<input name="sequence" type="number" min="0" [(ngModel)]="operationDraft.sequence" required /></label>
                      <label>{{ "customerPortal.processStep" | hhTranslate: "Process step" }}<input name="processStep" [(ngModel)]="operationDraft.processStep" required /></label>
                      <label>{{ "customerPortal.operationOperator" | hhTranslate: "Operator" }}<input name="operator" [(ngModel)]="operationDraft.operator" required /></label>
                      <label>{{ "customerPortal.operationInput" | hhTranslate: "Input quantity" }}<input name="inputQuantity" type="number" min="0.001" step="0.001" [(ngModel)]="operationDraft.inputQuantity" required /></label>
                      <label>{{ "customerPortal.operationOutput" | hhTranslate: "Output quantity" }}<input name="outputQuantity" type="number" min="0" step="0.001" [(ngModel)]="operationDraft.outputQuantity" required /></label>
                      <label>{{ "customerPortal.qcStatus" | hhTranslate: "QC status" }}<input name="qcStatus" [(ngModel)]="operationDraft.qcStatus" required /></label>
                      <div class="review-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="operationBusy" /><hh-action-button kind="secondary" icon="close" type="button" [label]="'common.cancel' | hhTranslate: 'Cancel'" [disabled]="operationBusy" (pressed)="cancelOperationEntry()" /></div>
                    </form>
                    @if (operationError) { <p class="review-error" role="alert">{{ operationError }}</p> }
                  }
                  @if ((batch.operations?.length ?? 0) > 0) {
                    <div class="operations" [attr.aria-label]="'customerPortal.operationMeasurements' | hhTranslate: 'Operation measurements'">
                      @for (operation of batch.operations ?? []; track operation.id) {
                        <div class="operation-row">
                          <div class="operation-summary">
                            <strong>{{ operation.sequence }} · {{ operation.processStep }}</strong>
                            <span>
                              {{
                                "customerPortal.operationMassBalance"
                                  | hhTranslate
                                    : "Input {{input}} · Output {{output}} · Loss {{loss}}"
                                    : {
                                        input: (operation.inputQuantity | number: "1.0-2") ?? "",
                                        output: (operation.outputQuantity | number: "1.0-2") ?? "",
                                        loss: (operation.lossQuantity | number: "1.0-2") ?? "",
                                      }
                              }}
                            </span>
                          </div>
                          @if (operation.lossQuantity > 0 && !isLossReviewed(operation.id)) {
                            <div class="loss-review">
                              <label>
                                {{ "customerPortal.lossReviewer" | hhTranslate: "Reviewer" }}
                                <input
                                  [value]="reviewerDrafts[operation.id] || ''"
                                  (input)="setReviewer(operation.id, $any($event.target).value)"
                                />
                              </label>
                              <label>
                                {{ "customerPortal.lossReviewNotes" | hhTranslate: "Review notes" }}
                                <textarea
                                  [value]="notesDrafts[operation.id] || ''"
                                  (input)="setReviewNotes(operation.id, $any($event.target).value)"
                                  rows="2"
                                ></textarea>
                              </label>
                              <div class="review-actions">
                                <hh-action-button opRequires="manufacturing.production.execute"
                                  kind="primary"
                                  icon="check"
                                  [label]="'customerPortal.approveLoss' | hhTranslate: 'Approve loss'"
                                  [disabled]="reviewingOperationId === operation.id"
                                  (pressed)="reviewLoss(batch, operation, 'Approved')"
                                />
                                <hh-action-button opRequires="manufacturing.production.execute"
                                  kind="secondary"
                                  icon="close"
                                  [label]="'customerPortal.rejectLoss' | hhTranslate: 'Reject loss'"
                                  [disabled]="reviewingOperationId === operation.id"
                                  (pressed)="reviewLoss(batch, operation, 'Rejected')"
                                />
                              </div>
                            </div>
                          } @else if (isLossReviewed(operation.id)) {
                            <span class="reviewed">
                              {{ "customerPortal.lossReviewed" | hhTranslate: "Loss review recorded" }}
                            </span>
                          }
                        </div>
                      }
                    </div>
                  }
                  @if (reviewError) {
                    <p class="review-error" role="alert">{{ reviewError }}</p>
                  }
                </article>
              }
            </div>
          }
        </section>
      </ng-template>
    </hh-page-layout>
  `,
  styles: [
    `
      :host {
        font-family: var(--font-sans);
      }
      .section {
        margin-bottom: var(--space-xl);
      }
      h2 {
        font-size: var(--font-size-section);
        font-weight: var(--font-weight-semibold);
        margin: 0 0 var(--space-md);
      }
      .cards {
        display: grid;
        gap: var(--space-md);
        grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
      }
      .card {
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-card);
        padding: var(--space-md);
      }
      header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: var(--space-sm);
      }
      .status {
        font-size: var(--font-size-caption);
        color: var(--text-secondary);
        text-transform: uppercase;
      }
      .meta {
        font-size: var(--font-size-caption);
        color: var(--text-secondary);
        margin: var(--space-xs) 0 var(--space-sm);
      }
      .batch-cost { display: flex; align-items: center; justify-content: space-between; gap: var(--space-sm); margin: var(--space-sm) 0; padding: var(--space-xs) var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-sm); color: var(--text-secondary); font-size: var(--font-size-caption); }
      .cost-action:disabled { opacity: .6; cursor: wait; }
      .empty {
        color: var(--text-secondary);
        font-size: var(--font-size-body);
      }
      .operations {
        display: grid;
        gap: var(--space-sm);
        margin-top: var(--space-md);
        padding-top: var(--space-md);
        border-top: 1px solid var(--border-subtle);
      }
      .operation-row {
        display: grid;
        gap: var(--space-sm);
        padding: var(--space-sm);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-sm);
      }
      .operation-summary {
        display: flex;
        justify-content: space-between;
        gap: var(--space-sm);
        color: var(--text-secondary);
        font-size: var(--font-size-caption);
      }
      .operation-summary strong {
        color: var(--text-primary);
      }
      .loss-review {
        display: grid;
        gap: var(--space-sm);
      }
      .loss-review label {
        display: grid;
        gap: var(--space-2xs);
        color: var(--text-secondary);
        font-size: var(--font-size-caption);
      }
      .loss-review input,
      .loss-review textarea {
        width: 100%;
        box-sizing: border-box;
        border: 1px solid var(--border-default);
        border-radius: var(--radius-sm);
        padding: var(--space-xs);
        color: var(--text-primary);
        background: var(--surface-white);
        font: inherit;
      }
      .review-actions {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
      }
      .reviewed {
        color: var(--color-success);
        font-size: var(--font-size-caption);
      }
      .review-error {
        color: var(--color-danger);
        font-size: var(--font-size-caption);
        margin: var(--space-xs) 0 0;
      }
      .operation-entry { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: var(--space-sm); margin-top: var(--space-sm); padding: var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-sm); }
      .operation-entry label { display: grid; gap: var(--space-2xs); color: var(--text-secondary); font-size: var(--font-size-caption); }
      .operation-entry input { width: 100%; box-sizing: border-box; border: 1px solid var(--border-default); border-radius: var(--radius-sm); padding: var(--space-xs); color: var(--text-primary); background: var(--surface-white); font: inherit; }
      .order-entry { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: var(--space-sm); align-items: end; }
      .order-entry label { display: grid; min-width: 0; gap: var(--space-2xs); color: var(--text-secondary); font-size: var(--font-size-caption); }
      .order-entry input { width: 100%; box-sizing: border-box; border: 1px solid var(--border-default); border-radius: var(--radius-sm); padding: var(--space-xs); color: var(--text-primary); background: var(--surface-white); font: inherit; }
      .order-entry hh-select { min-width: 0; }
      .workflow-reference {
        margin-bottom: var(--space-lg);
        padding: var(--space-md);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-md);
        background: var(--surface-subtle);
      }
      .workflow-reference__title {
        margin: 0 0 var(--space-sm);
        font-size: var(--font-size-caption);
        font-weight: var(--font-weight-semibold);
        color: var(--text-secondary);
      }
      .entity-workflow {
        margin: var(--space-sm) 0;
        overflow-x: auto;
      }
    `,
  ],
})
export class ProductionPageComponent implements OnInit {
  private readonly confirmService = inject(OperatorConfirmService);
  private readonly manufacturingApi = inject(ManufacturingApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  /** Plan 2.5: production orders and batches come a page at a time from the API, searched there (`q`). */
  /** Plan 2.4: the prints read the same lists (all pages) as the tables. */
  readonly orderPrintSource = (request: ManufacturingPageRequest) => this.manufacturingApi.getProductionOrdersPage(request);
  readonly batchPrintSource = (request: ManufacturingPageRequest) => this.manufacturingApi.getProductionBatchesPage(request);
  readonly orderList = new ServerPagedList<HisHopeProductionOrderDto>((request) => this.manufacturingApi.getProductionOrdersPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.productionLoadFailed") });
  readonly batchList = new ServerPagedList<HisHopeProductionBatchDto>((request) => this.manufacturingApi.getProductionBatchesPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.productionLoadFailed"), onLoaded: (batches) => this.loadBatchCosts(batches) });
  /** "Create batch" pickers: released orders and released lots, searched on the server (`q`), first 20 matches. */
  readonly releasedOrderSearch: EntityPickerSearch<HisHopeProductionOrderDto> = (request) => this.manufacturingApi.getProductionOrdersPage(request, { status: "Released" });
  readonly releasedLotSearch: EntityPickerSearch<HisHopeLotDto> = (request) => this.manufacturingApi.getLotsPage({ ...request, disposition: "Released" });
  readonly orderLabel = productionOrderPickerLabel;
  readonly lotLabel = (lot: HisHopeLotDto) => lotPickerLabel(lot, this.i18n.locale());
  /** The last action hit an order or batch someone else changed (409 concurrency_conflict). */
  conflict = false;
  tenantLabel: string | null = null;
  reviewerDrafts: Record<string, string> = {};
  notesDrafts: Record<string, string> = {};
  reviewedLossOperations = new Set<string>();
  reviewingOperationId: string | null = null;
  reviewError = "";
  operationBatchId: string | null = null;
  operationBusy = false;
  operationError = "";
  operationDraft = { sequence: 1, processStep: "", operator: "", inputQuantity: 0, outputQuantity: 0, qcStatus: "Pending" };
  productionOrderBusy = false;
  productionOrderError = "";
  productionOrderDraft = { orderNumber: "", productSku: "", recipeId: "", targetQuantity: 0, outputUom: "kg" };
  productionBatchBusy = false;
  productionBatchError = "";
  productionBatchDraft = { productionOrderId: "", batchNumber: "", plannedQuantity: 0, machineId: "", inputLotId: "", inputQuantity: 0 };
  recipes: HisHopeRecipeDto[] = [];
  machines: HisHopeManufacturingMachineDto[] = [];
  batchActionId: string | null = null;
  batchActionError = "";
  batchCosts: Record<string, HisHopeProductionBatchCostDto | null> = {};
  costActionId: string | null = null;
  /** The batch list was requested for this tenant (it is shared by the Production batches and Operations tabs). */
  private batchesRequested = false;
  /**
   * Each tab loads on first view: Production orders (the order page and the recipes of its form),
   * Production batches (the batch page and the available machines of its form), Operations (the batch page).
   * The order and lot pickers search the server and need no preload. `?tab=` deep-links a tab.
   */
  readonly tabs = hisHopeLazyTabs<ProductionTab>({
    tabs: ["orders", "batches", "operations", "recipes"],
    resetOn: this.tenantContext.activeTenantKey$.pipe(tap(() => { this.batchesRequested = false; this.conflict = false; })),
    loaders: {
      orders: () => { this.orderList.load(); return this.loadRecipes(); },
      batches: () => { this.loadBatches(); return this.loadMachines(); },
      operations: () => { this.loadBatches(); },
    },
  });

  get pageSubtitle(): string {
    this.i18n.locale();
    return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", {
      tenant:
        this.tenantLabel ??
        this.i18n.t("customerPortal.tenantUnknown", "—"),
    });
  }

  productionOrderStatusLabel(status: string): string {
    return portalEnumLabel(this.i18n, "productionOrderStatus", status);
  }

  productionBatchStatusLabel(status: string): string {
    return portalEnumLabel(this.i18n, "productionBatchStatus", status);
  }

  readonly loadBatchStatusHistory = (batchId: string) => this.manufacturingApi.getBatchStatusHistory(batchId);
  readonly batchStatusLabelFn = (status: string) => this.productionBatchStatusLabel(status);
  readonly loadCrossEntityWorkflow = (entityType: string, entityId: string) =>
    this.manufacturingApi.getCrossEntityWorkflow(entityType, entityId);

  get referenceWorkflowSteps(): HisHopeWorkflowStepRenderModel[] {
    this.i18n.locale();
    const entityType = this.tabs.active() === "batches" ? "production-batch" : "production-order";
    return buildManufacturingWorkflowSteps(entityType, (group, key) =>
      portalEnumLabel(this.i18n, group as "productionOrderStatus" | "productionBatchStatus", key),
    ).map((step) => ({ ...step, state: "upcoming" as const }));
  }

  orderWorkflowSteps(status: string): HisHopeWorkflowStepRenderModel[] {
    this.i18n.locale();
    return buildManufacturingWorkflowRenderModel("production-order", status, (group, key) =>
      portalEnumLabel(this.i18n, group as "productionOrderStatus", key),
    );
  }

  batchWorkflowSteps(status: string): HisHopeWorkflowStepRenderModel[] {
    this.i18n.locale();
    return buildManufacturingWorkflowRenderModel("production-batch", status, (group, key) =>
      portalEnumLabel(this.i18n, group as "productionBatchStatus", key),
    );
  }

  createProductionOrder(): void {
    const draft = this.productionOrderDraft;
    const recipeIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
    if (!draft.orderNumber.trim() || !draft.productSku.trim() || !recipeIdPattern.test(draft.recipeId.trim()) || draft.targetQuantity <= 0 || !draft.outputUom.trim()) {
      this.productionOrderError = this.i18n.t("customerPortal.productionOrderFormInvalid", "Order number, SKU, valid recipe ID and positive quantity are required.");
      return;
    }
    this.productionOrderBusy = true;
    this.productionOrderError = "";
    this.manufacturingApi.createProductionOrder({ ...draft, orderNumber: draft.orderNumber.trim(), productSku: draft.productSku.trim(), recipeId: draft.recipeId.trim(), outputUom: draft.outputUom.trim() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.productionOrderBusy = false; this.productionOrderDraft = { ...draft, orderNumber: "", productSku: "", targetQuantity: 0 }; this.orderList.load(); this.cdr.markForCheck(); },
      error: (error) => { this.productionOrderError = this.errors.message(error, "customerPortal.productionOrderSaveFailed"); this.productionOrderBusy = false; this.cdr.markForCheck(); },
    });
  }

  createProductionBatch(): void {
    const draft = this.productionBatchDraft;
    const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
    if (!uuid.test(draft.productionOrderId) || !draft.batchNumber.trim() || draft.plannedQuantity <= 0 || !uuid.test(draft.inputLotId) || draft.inputQuantity <= 0 || (draft.machineId.trim() && !uuid.test(draft.machineId.trim()))) {
      this.productionBatchError = this.i18n.t("customerPortal.productionBatchFormInvalid", "A released order, batch number and positive quantity are required.");
      return;
    }
    this.productionBatchBusy = true;
    this.productionBatchError = "";
    this.manufacturingApi.reserveLot(draft.inputLotId, { referenceType: "ProductionOrder", referenceId: draft.productionOrderId, quantity: draft.inputQuantity }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (reservation) => this.manufacturingApi.createProductionBatch({ productionOrderId: draft.productionOrderId, batchNumber: draft.batchNumber.trim(), plannedQuantity: draft.plannedQuantity, machineId: draft.machineId.trim() || undefined, inputs: [{ lotId: draft.inputLotId, reservationId: reservation.id, quantity: draft.inputQuantity }] }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.productionBatchBusy = false; this.productionBatchDraft = { ...draft, batchNumber: "", plannedQuantity: 0, inputQuantity: 0 }; this.batchList.load(); this.tabs.reload("orders"); this.cdr.markForCheck(); },
        error: (error) => { this.productionBatchError = this.errors.message(error, "customerPortal.productionBatchSaveFailed"); this.productionBatchBusy = false; this.cdr.markForCheck(); },
      }),
      error: (error) => { this.productionBatchError = this.errors.message(error, "customerPortal.reservationSaveFailed"); this.productionBatchBusy = false; this.cdr.markForCheck(); },
    });
  }

  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((label) => {
        this.tenantLabel = label;
        this.cdr.markForCheck();
      });

    this.tabs.start();
  }

  /** Recipes offered by the "Create production order" form. */
  private loadRecipes(): Observable<unknown> {
    return this.manufacturingApi.getRecipes(undefined, true).pipe(tap({ next: (recipes) => { this.recipes = recipes ?? []; this.cdr.markForCheck(); }, error: (error) => { this.productionOrderError = this.errors.message(error, "customerPortal.recipesLoadFailed"); this.cdr.markForCheck(); } }));
  }

  /** Available machines offered by the "Create production batch" form. */
  private loadMachines(): Observable<unknown> {
    return this.manufacturingApi.getMachines("Available").pipe(tap({ next: (machines) => { this.machines = machines ?? []; this.cdr.markForCheck(); }, error: (error) => { this.productionBatchError = this.errors.message(error, "customerPortal.machinesLoadFailed"); this.cdr.markForCheck(); } }));
  }

  /** The batch page, once per tenant for the batches and operations tabs (it shows its own loading and errors). */
  private loadBatches(): void {
    if (this.batchesRequested) return;
    this.batchesRequested = true;
    this.batchList.load();
  }

  /** Re-fetches orders and batches so the user sees the version someone else saved, then acts again. */
  reloadAfterConflict(): void {
    this.conflict = false;
    this.productionOrderError = "";
    this.batchActionError = "";
    if (this.orderList.loaded()) this.orderList.load();
    if (this.batchesRequested) this.batchList.load();
  }

  private actionFailed(error: unknown): void {
    this.conflict = isConcurrencyConflict(error);
  }

  async releaseOrder(order: HisHopeProductionOrderDto): Promise<void> { if (!(await this.confirmService.confirmAction("releaseOrder"))) return;
    this.conflict = false;
    this.manufacturingApi
      .releaseProductionOrder(order.id, order)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.orderList.replace(updated);
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.actionFailed(error);
          this.productionOrderError = this.errors.message(error, "customerPortal.releaseOrderFailed");
          this.cdr.markForCheck();
        },
      });
  }

  private loadBatchCosts(batches: HisHopeProductionBatchDto[]): void {
    for (const batch of batches) {
      this.manufacturingApi.getProductionBatchCost(batch.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (cost) => { this.batchCosts = { ...this.batchCosts, [batch.id]: cost }; this.cdr.markForCheck(); },
      });
    }
  }

  calculateBatchCost(batch: HisHopeProductionBatchDto): void {
    this.costActionId = batch.id;
    this.manufacturingApi.calculateProductionBatchCost(batch.id, { currency: "VND", actor: "operator" }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (cost) => { this.batchCosts = { ...this.batchCosts, [batch.id]: cost }; this.costActionId = null; this.cdr.markForCheck(); },
      error: (error) => { this.batchActionError = this.errors.message(error, "customerPortal.batchCostFailed"); this.costActionId = null; this.cdr.markForCheck(); },
    });
  }

  cancelOrder(order: HisHopeProductionOrderDto): void {
    this.productionOrderBusy = true;
    this.conflict = false;
    this.manufacturingApi.cancelProductionOrder(order.id, order).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.orderList.replace(updated); this.productionOrderBusy = false; this.cdr.markForCheck(); },
      error: (error) => { this.actionFailed(error); this.productionOrderError = this.errors.message(error, "customerPortal.cancelOrderFailed"); this.productionOrderBusy = false; this.cdr.markForCheck(); },
    });
  }

  startBatch(batch: HisHopeProductionBatchDto): void {
    this.batchActionId = batch.id;
    this.batchActionError = "";
    this.conflict = false;
    this.manufacturingApi
      .startProductionBatch(batch.id, batch)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.batchList.replace(updated);
          this.batchActionId = null;
          this.cdr.markForCheck();
        },
        error: (error) => { this.actionFailed(error); this.batchActionError = this.errors.message(error, "customerPortal.batchTransitionFailed"); this.batchActionId = null; this.cdr.markForCheck(); },
      });
  }

  async transitionBatch(batch: HisHopeProductionBatchDto, action: "pause" | "resume" | "complete"): Promise<void> { if (action === "complete" && !(await this.confirmService.confirmAction("completeBatch"))) return;
    this.batchActionId = batch.id;
    this.batchActionError = "";
    this.conflict = false;
    const request = action === "pause" ? this.manufacturingApi.pauseProductionBatch(batch.id, batch) : action === "resume" ? this.manufacturingApi.resumeProductionBatch(batch.id, batch) : this.manufacturingApi.completeProductionBatch(batch.id, batch);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.batchList.replace(updated); this.batchActionId = null; this.cdr.markForCheck(); },
      error: (error) => { this.actionFailed(error); this.batchActionError = this.errors.message(error, "customerPortal.batchTransitionFailed"); this.batchActionId = null; this.cdr.markForCheck(); },
    });
  }

  cancelBatch(batch: HisHopeProductionBatchDto): void {
    this.batchActionId = batch.id;
    this.conflict = false;
    this.manufacturingApi.cancelProductionBatch(batch.id, batch).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.batchList.replace(updated); this.batchActionId = null; this.cdr.markForCheck(); },
      error: (error) => { this.actionFailed(error); this.batchActionError = this.errors.message(error, "customerPortal.cancelBatchFailed"); this.batchActionId = null; this.cdr.markForCheck(); },
    });
  }

  startOperationEntry(batch: HisHopeProductionBatchDto): void {
    this.operationBatchId = batch.id;
    this.operationError = "";
    this.operationDraft = { sequence: (batch.operations?.length ?? 0) + 1, processStep: "", operator: "", inputQuantity: batch.operations?.at(-1)?.outputQuantity ?? batch.plannedQuantity, outputQuantity: 0, qcStatus: "Pending" };
    this.cdr.markForCheck();
  }

  cancelOperationEntry(): void {
    if (this.operationBusy) return;
    this.operationBatchId = null;
    this.operationError = "";
  }

  recordOperation(batch: HisHopeProductionBatchDto): void {
    if (!this.operationDraft.processStep.trim() || !this.operationDraft.operator.trim() || this.operationDraft.inputQuantity <= 0 || this.operationDraft.outputQuantity < 0) {
      this.operationError = this.i18n.t("customerPortal.operationFormInvalid", "Process step, operator and valid quantities are required.");
      return;
    }
    this.operationBusy = true;
    this.operationError = "";
    this.manufacturingApi.recordProductionOperation(batch.id, { ...this.operationDraft, processStep: this.operationDraft.processStep.trim(), operator: this.operationDraft.operator.trim(), startedAt: new Date().toISOString() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (operation) => { this.batchList.items.update((batches) => batches.map((candidate) => candidate.id === batch.id ? { ...candidate, operations: [...(candidate.operations ?? []), operation] } : candidate)); this.operationBatchId = null; this.operationBusy = false; this.cdr.markForCheck(); },
      error: (error) => { this.operationError = this.errors.message(error, "customerPortal.operationSaveFailed"); this.operationBusy = false; this.cdr.markForCheck(); },
    });
  }

  setReviewer(operationId: string, reviewer: string): void {
    this.reviewerDrafts[operationId] = reviewer;
  }

  setReviewNotes(operationId: string, notes: string): void {
    this.notesDrafts[operationId] = notes;
  }

  isLossReviewed(operationId: string): boolean {
    return this.reviewedLossOperations.has(operationId);
  }

  reviewLoss(
    batch: HisHopeProductionBatchDto,
    operation: HisHopeOperationExecutionDto,
    decision: "Approved" | "Rejected",
  ): void {
    const reviewer = (this.reviewerDrafts[operation.id] ?? "").trim();
    if (!reviewer) {
      this.reviewError = this.i18n.t(
        "customerPortal.lossReviewerRequired",
        "Reviewer is required.",
      );
      this.cdr.markForCheck();
      return;
    }
    this.reviewingOperationId = operation.id;
    this.reviewError = "";
    this.manufacturingApi
      .reviewLoss(batch.id, operation.id, {
        decision,
        reviewer,
        notes: (this.notesDrafts[operation.id] ?? "").trim() || undefined,
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.reviewedLossOperations.add(operation.id);
          this.reviewingOperationId = null;
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.reviewingOperationId = null;
          this.reviewError = this.errors.message(error, "customerPortal.lossReviewFailed");
          this.cdr.markForCheck();
        },
      });
  }
}
