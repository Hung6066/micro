import { signal } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse, provideHttpClient } from "@angular/common/http";
import { provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { BehaviorSubject, of, throwError } from "rxjs";
import { HisHopeDialogRef, HisHopeDialogService } from "@his-hope/frontend-foundation/ui/dialogs";
import type { HisHopeRecipeDto } from "@his-hope/frontend-foundation/contracts";
import { RecipesPageComponent } from "./recipes-page.component";
import { RecipeCreateDialogComponent } from "./recipe-create-dialog.component";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { MfgPermission, OperatorPermissionService } from "../../core/services/operator-permission.service";

/** Permission list as the BFF returns it: null until it loads, then the user's codes. */
class FakePermissions {
  readonly granted = signal<ReadonlySet<string> | null>(null);
  can(code: string): boolean { const granted = this.granted(); return granted === null || granted.has(code); }
  canAny(codes: readonly string[]): boolean { return codes.length === 0 || codes.some((code) => this.can(code)); }
}

const tenantContext = {
  activeTenantKey$: new BehaviorSubject<string | null>("nacoms"),
  activeTenantLabel$: new BehaviorSubject<string | null>("Nacoms Food"),
  getActiveTenantKey: () => "nacoms",
};

describe("RecipesPageComponent create button (manufacturing.recipe.manage)", () => {
  let permissions: FakePermissions;
  let getRecipesPage: jasmine.Spy;
  let dialogOpen: jasmine.Spy;

  beforeEach(() => {
    permissions = new FakePermissions();
    getRecipesPage = jasmine.createSpy("getRecipesPage").and.returnValue(of({ items: [] as HisHopeRecipeDto[], totalCount: 0, page: 1, pageSize: 50 }));
    dialogOpen = jasmine.createSpy("open").and.returnValue({ afterClosed: () => of(true) });
    TestBed.configureTestingModule({
      imports: [RecipesPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        { provide: ManufacturingApiService, useValue: { getRecipesPage } },
        { provide: TenantContextService, useValue: tenantContext },
        { provide: OperatorPermissionService, useValue: permissions },
        { provide: HisHopeDialogService, useValue: { open: dialogOpen } },
      ],
    });
  });

  function render() {
    const fixture = TestBed.createComponent(RecipesPageComponent);
    fixture.detectChanges();
    const button = () => fixture.nativeElement.querySelector("[data-testid=recipe-create]") as HTMLElement;
    return { fixture, button };
  }

  it("shows the create button to a user holding manufacturing.recipe.manage and opens the create form", () => {
    permissions.granted.set(new Set([MfgPermission.recipeManage]));
    const { fixture, button } = render();

    expect(button()).withContext("create button rendered").not.toBeNull();
    expect(button().style.display).toBe("");
    expect(button().getAttribute("aria-hidden")).toBeNull();
    expect(button().textContent).toContain("Create recipe");

    getRecipesPage.calls.reset();
    (button().querySelector("button") as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(dialogOpen).toHaveBeenCalledTimes(1);
    expect(dialogOpen.calls.mostRecent().args[0]).toBe(RecipeCreateDialogComponent);
    // Saved: the list reloads so the new Draft recipe shows.
    expect(getRecipesPage).toHaveBeenCalledTimes(1);
  });

  it("hides the create button from a user without manufacturing.recipe.manage", () => {
    permissions.granted.set(new Set([MfgPermission.recipeApprove, MfgPermission.productionPlan]));
    const { button } = render();

    expect(button().style.display).toBe("none");
    expect(button().getAttribute("aria-hidden")).toBe("true");
  });

  it("keeps the button visible while the permission list is unknown (the API still answers 403)", () => {
    const { button } = render();
    expect(button().style.display).toBe("");
  });
});

describe("RecipeCreateDialogComponent (POST /api/v1/manufacturing/recipes)", () => {
  let createRecipe: jasmine.Spy;
  let close: jasmine.Spy;

  beforeEach(() => {
    createRecipe = jasmine.createSpy("createRecipe").and.returnValue(of({ id: "r1" }));
    close = jasmine.createSpy("close");
    TestBed.configureTestingModule({
      imports: [RecipeCreateDialogComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        { provide: ManufacturingApiService, useValue: { createRecipe } },
        { provide: TenantContextService, useValue: tenantContext },
        { provide: HisHopeDialogRef, useValue: { close } },
      ],
    });
  });

  function fill(componentsText: string) {
    const fixture = TestBed.createComponent(RecipeCreateDialogComponent);
    fixture.detectChanges();
    const dialog = fixture.componentInstance;
    dialog.formGroup.patchValue({ productSku: "  FG-MANGO-500 ", version: 3, processStep: "drying", outputUom: "kg", targetYieldPercent: 42.5, componentsText });
    return { fixture, dialog };
  }

  it("sends the CreateRecipeRequest fields as a Draft (tenant from the header, not the body) and closes", () => {
    const { dialog } = fill("RM-MANGO, 2.5, kg\n\n  SUGAR , 0.2 , kg ");
    dialog.save();

    expect(createRecipe).toHaveBeenCalledOnceWith({
      productSku: "FG-MANGO-500",
      version: 3,
      processStep: "drying",
      outputUom: "kg",
      targetYieldPercent: 42.5,
      components: [
        { ingredientSku: "RM-MANGO", quantity: 2.5, uom: "kg" },
        { ingredientSku: "SUGAR", quantity: 0.2, uom: "kg" },
      ],
      active: false,
      status: "Draft",
    });
    expect(close).toHaveBeenCalledWith(true);
  });

  it("refuses a malformed component line instead of silently dropping it", () => {
    const { dialog } = fill("RM-MANGO, 2.5, kg\nSUGAR, -1, kg");
    dialog.save();
    expect(createRecipe).not.toHaveBeenCalled();
    expect(dialog.error).toBeTruthy();
  });

  it("shows the API error and stays open when the version already exists (409)", () => {
    createRecipe.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "recipe_version_exists" } })));
    const { dialog } = fill("RM-MANGO, 1, kg");
    dialog.save();
    expect(close).not.toHaveBeenCalled();
    expect(dialog.saving).toBeFalse();
    expect(dialog.error).toBeTruthy();
  });
});
