import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeWorkflowStepperComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import { HisHopeDialogService } from "@his-hope/frontend-foundation/ui/dialogs";
import {
  HisHopeApiErrorMessageService as ApiErrorMessageService,
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { HisHopeRecipeDto } from "@his-hope/frontend-foundation/contracts";
import type { HisHopePageQuery } from "@his-hope/frontend-foundation/contracts";
import { ConcurrencyConflictNoticeComponent } from "../../core/components/concurrency-conflict-notice.component";
import { isConcurrencyConflict } from "../../core/http/row-version";
import { MANUFACTURING_PAGE_SIZE, toManufacturingPage, toPageRequest } from "../../core/utils/server-paged-list";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { buildEntityWorkflowSteps, buildReferenceWorkflowSteps } from "../../core/utils/manufacturing-workflow.util";
import { portalEnumLabel } from "../../core/utils/portal-label.util";
import { RecipeCreateDialogComponent } from "./recipe-create-dialog.component";
import { RequiresPermissionDirective } from "../../core/directives/requires-permission.directive";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RequiresPermissionDirective, CommonModule, HisHopeActionButtonComponent, HisHopeDataTableCellDirective, HisHopeDataTableComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeTranslatePipe, HisHopeWorkflowStepperComponent, ConcurrencyConflictNoticeComponent],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader [title]="'customerPortal.recipesTitle' | hhTranslate: 'Recipe management'" [subtitle]="pageSubtitle" />
      <section class="workflow-reference" data-testid="recipe-workflow-reference">
        <h2 class="workflow-reference__title">{{ "customerPortal.workflowRecipe" | hhTranslate: "Recipe lifecycle" }}</h2>
        <hh-workflow-stepper [ariaLabel]="'customerPortal.workflowRecipe' | hhTranslate: 'Recipe lifecycle'" [steps]="referenceWorkflowSteps" />
      </section>
      <div class="toolbar">
        <span class="count">{{ totalRecipes }} {{ "customerPortal.recipes" | hhTranslate: "Recipes" }}</span>
        <div class="toolbar-actions">
          <hh-action-button kind="secondary" icon="refresh" [label]="'admin.refresh' | hhTranslate: 'Refresh'" [disabled]="loading" (pressed)="load()" />
          <!-- Shown to users holding manufacturing.recipe.manage (the server enforces it on POST /recipes too). -->
          <hh-action-button data-testid="recipe-create" opRequires="manufacturing.recipe.manage" kind="primary" icon="add" [label]="'operator.recipes.create' | hhTranslate: 'Create recipe'" (pressed)="openCreate()" />
        </div>
      </div>
      @if (conflict) { <op-concurrency-conflict [busy]="loading" (reload)="reloadAfterConflict()" /> }
      <!-- Plan 2.5: paged and searched by the API (page, pageSize, q over SKU and process step). -->
      <hh-data-table
        [label]="'customerPortal.recipes' | hhTranslate: 'Recipes'"
        [columns]="columns"
        [rows]="rows"
        [loading]="loading"
        [error]="error"
        mode="server"
        [totalItems]="totalRecipes"
        [query]="recipeQuery"
        [pageSize]="recipeQuery.pageSize"
        (queryChange)="onRecipeQueryChange($event)"
        [empty]="!loading && !error && !rows.length"
        [emptyMessage]="'table.empty' | hhTranslate: 'No data'"
        (retry)="load()"
      >
      <ng-template hhDataTableCell="workflow" let-row>
        <hh-workflow-stepper
          class="entity-workflow"
          [attr.data-testid]="'recipe-workflow-' + row['id']"
          [ariaLabel]="'customerPortal.workflowRecipe' | hhTranslate: 'Recipe lifecycle'"
          [steps]="recipeWorkflowSteps(recipeStatusFromRow(row))"
        />
      </ng-template>
      <ng-template hhDataTableCell="actions" let-row>
        @if (row['rawStatus'] === 'Draft') {
          <hh-action-button opRequires="manufacturing.recipe.manage" kind="row" mode="icon-only" icon="send" [label]="'customerPortal.submitRecipe' | hhTranslate: 'Submit'" [disabled]="saving" (pressed)="transition(row, 'submit')" />
        }
        @if (row['rawStatus'] === 'Submitted') {
          <hh-action-button opRequires="manufacturing.recipe.approve" kind="primary" mode="icon-only" icon="verified" [label]="'customerPortal.approveRecipe' | hhTranslate: 'Approve'" [disabled]="saving" (pressed)="transition(row, 'approve')" />
        }
        @if (row['rawStatus'] === 'Approved') {
          <hh-action-button opRequires="manufacturing.recipe.approve" kind="row" mode="icon-only" icon="archive" [label]="'customerPortal.retireRecipe' | hhTranslate: 'Retire'" [disabled]="saving" (pressed)="transition(row, 'retire')" />
        }
      </ng-template>
      </hh-data-table>
      @if (actionError && !conflict) { <p class="action-error" role="alert">{{ actionError }}</p> }
    </hh-page-layout>
  `,
  styles: [`:host { display: block; font-family: var(--font-sans); } .workflow-reference { margin-bottom: var(--space-lg); padding: var(--space-md); border: 1px solid var(--border-subtle); border-radius: var(--radius-md); background: var(--surface-subtle); } .workflow-reference__title { margin: 0 0 var(--space-sm); font-size: var(--font-size-caption); font-weight: var(--font-weight-semibold); color: var(--text-secondary); } .entity-workflow { overflow-x: auto; } .action-error { margin: var(--space-md) 0 0; color: var(--color-danger); } .toolbar { display: flex; align-items: center; justify-content: space-between; gap: var(--space-md); margin-bottom: var(--space-md); } .count { color: var(--text-secondary); } .toolbar-actions { display: flex; gap: var(--space-sm); }`],
})
export class RecipesPageComponent implements OnInit {
  private readonly confirmService = inject(OperatorConfirmService);
  private readonly api = inject(ManufacturingApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly dialog = inject(HisHopeDialogService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  recipes: HisHopeRecipeDto[] = [];
  rows: Record<string, unknown>[] = [];
  totalRecipes = 0;
  recipeQuery: HisHopePageQuery = { page: 1, pageSize: MANUFACTURING_PAGE_SIZE };
  /** The last submit/approve/retire hit a recipe someone else changed (409 concurrency_conflict). */
  conflict = false;
  loading = true;
  saving = false;
  error = "";
  actionError = "";
  actor = "operator";
  tenantLabel: string | null = null;

  get pageSubtitle(): string { this.i18n.locale(); return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", { tenant: this.tenantLabel ?? "—" }); }
  get referenceWorkflowSteps() { return buildReferenceWorkflowSteps(this.i18n, "recipe"); }
  recipeWorkflowSteps(status: string) { return buildEntityWorkflowSteps(this.i18n, "recipe", status); }
  recipeStatusFromRow(row: Record<string, unknown>): string {
    return String(row["rawStatus"] ?? row["status"] ?? "");
  }
  recipeStatusLabel(status: string): string { return portalEnumLabel(this.i18n, "governanceLifecycleStatus", status); }
  get columns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "productSku", label: this.i18n.t("customerPortal.productSku", "Product SKU") },
      { key: "version", label: this.i18n.t("customerPortal.recipeVersion", "Version") },
      { key: "processStep", label: this.i18n.t("customerPortal.processStep", "Process step") },
      { key: "targetYieldPercent", label: this.i18n.t("customerPortal.targetYield", "Target yield %") },
      { key: "componentSummary", label: this.i18n.t("customerPortal.recipeComponents", "Components") },
      { key: "status", label: this.i18n.t("common.status", "Status") },
      { key: "workflow", label: this.i18n.t("customerPortal.columnWorkflow", "Workflow"), sortable: false },
      { key: "createdAt", label: this.i18n.t("common.createdAt", "Created") },
      { key: "actions", label: this.i18n.t("common.actions", "Actions"), sortable: false, hideable: false },
    ];
  }
  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((label) => { this.tenantLabel = label; this.cdr.markForCheck(); });
    this.tenantContext.activeTenantKey$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }
  onRecipeQueryChange(query: HisHopePageQuery): void {
    this.recipeQuery = { ...query, pageSize: query.pageSize || MANUFACTURING_PAGE_SIZE };
    this.load();
  }

  /** Re-fetches the recipes so the user sees the version someone else saved, then decides again. */
  reloadAfterConflict(): void {
    this.conflict = false;
    this.actionError = "";
    this.load();
  }

  load(): void {
    this.loading = true; this.error = "";
    const request = toPageRequest(this.recipeQuery);
    this.api.getRecipesPage(request).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        const page = toManufacturingPage(result, request);
        this.recipes = page.items;
        this.totalRecipes = page.totalCount;
        this.rows = this.recipes.map((recipe) => ({
          id: recipe.id,
          productSku: recipe.productSku,
          version: `v${recipe.version}`,
          processStep: recipe.processStep,
          targetYieldPercent: `${recipe.targetYieldPercent}%`,
          componentSummary: recipe.components.map((component) => `${component.ingredientSku} · ${component.quantity} ${component.uom}`).join("; "),
          status: this.recipeStatusLabel(recipe.status),
          rawStatus: recipe.status,
          createdAt: new Date(recipe.createdAt).toLocaleString(),
        }));
        this.loading = false; this.cdr.markForCheck();
      },
      error: (error) => { this.error = this.errors.message(error, "customerPortal.recipesLoadFailed"); this.loading = false; this.cdr.markForCheck(); },
    });
  }
  openCreate(): void {
    this.actionError = "";
    this.dialog.open(RecipeCreateDialogComponent, { width: "min(720px, calc(100vw - 2 * var(--space-lg)))", maxWidth: "calc(100vw - 2 * var(--space-lg))" }).afterClosed().pipe(takeUntilDestroyed(this.destroyRef)).subscribe((saved) => { if (saved) this.load(); });
  }
  async transition(row: Record<string, unknown>, action: "submit" | "approve" | "retire"): Promise<void> { if (action !== "submit" && !(await this.confirmService.confirmAction(action === "approve" ? "approveRecipe" : "retireRecipe"))) return;
    const recipe = this.recipes.find((item) => item.id === String(row["id"] ?? ""));
    if (!recipe) return;
    this.saving = true; this.actionError = ""; this.conflict = false;
    // If-Match with the version of the recipe on screen: one someone else changed is refused, not overwritten.
    const request = action === "submit" ? this.api.submitRecipe(recipe.id, this.actor, recipe) : action === "approve" ? this.api.approveRecipe(recipe.id, this.actor, undefined, undefined, recipe) : this.api.retireRecipe(recipe.id, this.actor, recipe);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.saving = false; this.load(); },
      error: (error) => { this.conflict = isConcurrencyConflict(error); this.actionError = this.errors.message(error, "customerPortal.recipeActionFailed"); this.saving = false; this.cdr.markForCheck(); },
    });
  }
}
