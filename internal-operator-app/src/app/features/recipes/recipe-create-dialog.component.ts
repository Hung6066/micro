import { Component, inject } from "@angular/core";
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from "@angular/forms";
import {
  HisHopeDialogRef,
  HisHopeEntityDialogComponent,
} from "@his-hope/frontend-foundation/ui/dialogs";
import { HisHopeApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import type { HisHopeCreateRecipeRequest } from "@his-hope/frontend-foundation/contracts";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

@Component({
  selector: "app-recipe-create-dialog",
  standalone: true,
  imports: [ReactiveFormsModule, HisHopeEntityDialogComponent, HisHopeTranslatePipe],
  template: `
    <hh-entity-dialog
      [title]="'customerPortal.createRecipe'"
      titleFallback="Create recipe version"
      sectionTitle="customerPortal.recipeDetails"
      sectionTitleFallback="Recipe details"
      sectionDescription="customerPortal.recipeDetailsDescription"
      sectionDescriptionFallback="Define the product, process and target yield."
      [saving]="saving"
      [formGroup]="formGroup"
      cancelLabel="common.cancel"
      (save)="save()"
      (cancel)="dialogRef.close()"
    >
      <form class="dialog-form" [formGroup]="formGroup" (ngSubmit)="save()">
        <div class="form-grid">
          <label>{{ 'customerPortal.productSku' | hhTranslate: 'Product SKU' }}<input formControlName="productSku" required /></label>
          <label>{{ 'customerPortal.recipeVersion' | hhTranslate: 'Version' }}<input formControlName="version" type="number" min="1" required /></label>
          <label>{{ 'customerPortal.processStep' | hhTranslate: 'Process step' }}<input formControlName="processStep" required /></label>
          <label>{{ 'customerPortal.outputUom' | hhTranslate: 'Output UOM' }}<input formControlName="outputUom" required /></label>
          <label>{{ 'customerPortal.targetYield' | hhTranslate: 'Target yield %' }}<input formControlName="targetYieldPercent" type="number" min="0.01" max="100" step="0.01" required /></label>
        </div>
        <label class="wide">{{ 'customerPortal.recipeComponents' | hhTranslate: 'Components (one SKU, quantity, UOM per line)' }}<textarea formControlName="componentsText" rows="5" required [placeholder]="'operator.recipes.componentsPlaceholder' | hhTranslate: 'RM-MANGO, 1, kg'"></textarea></label>
        @if (error) { <p class="error" role="alert">{{ error }}</p> }
      </form>
    </hh-entity-dialog>
  `,
  styles: [`
    :host { display: block; }
    .dialog-form { display: grid; gap: var(--space-lg); }
    .form-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-md); }
    label { display: grid; gap: var(--space-2xs); color: var(--text-primary); font-size: var(--font-size-caption); }
    input, textarea { width: 100%; box-sizing: border-box; border: 1px solid var(--border-default); border-radius: var(--radius-control); padding: var(--space-sm); background: var(--surface); color: var(--text-primary); font: inherit; }
    input:focus, textarea:focus { outline: var(--focus-ring-width) solid var(--color-focus); outline-offset: 1px; }
    .wide { grid-column: 1 / -1; }
    .error { margin: 0; color: var(--color-danger); }
    @media (max-width: 640px) { .form-grid { grid-template-columns: 1fr; } .wide { grid-column: auto; } }
  `],
})
export class RecipeCreateDialogComponent {
  readonly dialogRef = inject(HisHopeDialogRef<RecipeCreateDialogComponent>);
  private readonly api = inject(ManufacturingApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  saving = false;
  error = "";
  readonly formGroup = new FormGroup({
    productSku: new FormControl("", { nonNullable: true, validators: Validators.required }),
    version: new FormControl(1, { nonNullable: true, validators: [Validators.required, Validators.min(1)] }),
    processStep: new FormControl("drying", { nonNullable: true, validators: Validators.required }),
    outputUom: new FormControl("kg", { nonNullable: true, validators: Validators.required }),
    targetYieldPercent: new FormControl(80, { nonNullable: true, validators: [Validators.required, Validators.min(0.01), Validators.max(100)] }),
    componentsText: new FormControl("", { nonNullable: true, validators: Validators.required }),
  });


  /**
   * Sends `POST /api/v1/manufacturing/recipes` (CreateRecipeRequest): product SKU, version, process step,
   * output UOM, target yield (0–100] and at least one component, created as a Draft that is then
   * submitted and approved. The tenant goes in the X-HisHope-Tenant header; the service puts it in the body.
   */
  save(): void {
    const components = this.parseComponents(this.formGroup.controls.componentsText.value);
    if (this.formGroup.invalid || !components) {
      this.formGroup.markAllAsTouched();
      this.error = this.i18n.t("customerPortal.recipeFormInvalid", "Complete the required recipe fields.");
      return;
    }
    const form = this.formGroup.getRawValue();
    if (!this.tenantContext.getActiveTenantKey() || !form.productSku.trim() || !form.processStep.trim() || !form.outputUom.trim()) {
      this.error = this.i18n.t("customerPortal.recipeFormInvalid", "Tenant, product SKU, yield and at least one valid component are required.");
      return;
    }
    const request: Omit<HisHopeCreateRecipeRequest, "tenantKey"> = {
      productSku: form.productSku.trim(),
      version: Math.trunc(Number(form.version)),
      processStep: form.processStep.trim(),
      outputUom: form.outputUom.trim(),
      targetYieldPercent: Number(form.targetYieldPercent),
      components,
      active: false,
      status: "Draft",
    };
    this.saving = true; this.error = "";
    this.api.createRecipe(request).subscribe({
      next: () => this.dialogRef.close(true),
      // 409 recipe_version_exists, 400 invalid_recipe ... come back as their localized message.
      error: (error: unknown) => { this.error = this.errors.message(error, "customerPortal.recipeSaveFailed"); this.saving = false; },
    });
  }

  /** One "SKU, quantity, UOM" per line; null when there is none or any line is malformed. */
  private parseComponents(text: string): HisHopeCreateRecipeRequest["components"] | null {
    const lines = text.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
    const components = lines.map((line) => {
      const [ingredientSku = "", quantity = "", uom = "", ...rest] = line.split(",").map((value) => value.trim());
      const amount = Number(quantity);
      return rest.length || !ingredientSku || !uom || !Number.isFinite(amount) || amount <= 0 ? null : { ingredientSku, quantity: amount, uom };
    });
    return components.length && components.every((component) => component !== null) ? (components as HisHopeCreateRecipeRequest["components"]) : null;
  }
}
