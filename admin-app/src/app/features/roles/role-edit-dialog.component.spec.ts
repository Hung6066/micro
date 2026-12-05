import { TestBed } from "@angular/core/testing";
import {
  HIS_HOPE_DIALOG_DATA,
  HisHopeDialogRef,
} from "@his-hope/frontend-foundation/ui/dialogs";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { of } from "rxjs";
import {
  PermissionDefinition,
  Role,
} from "../../core/contracts/admin.contracts";
import { RolesApiService } from "../../core/services/roles-api.service";
import { RoleEditDialogComponent } from "./role-edit-dialog.component";

describe("RoleEditDialogComponent", () => {
  const catalog: PermissionDefinition[] = [
    {
      code: "clinical.read",
      name: "Read clinical",
      group: "Clinical",
      isSystem: true,
    },
    {
      code: "clinical.sign",
      name: "Sign clinical",
      group: "Clinical",
      isSystem: true,
    },
    {
      code: "billing.view",
      name: "View billing",
      group: "Billing",
      isSystem: true,
    },
  ];

  function configure(
    data: Role | null = null,
  ): jasmine.SpyObj<RolesApiService> {
    const api = jasmine.createSpyObj<RolesApiService>("RolesApiService", [
      "getPermissions",
      "getRoleOwners",
      "createRole",
      "updateRole",
    ]);
    api.getPermissions.and.returnValue(of(catalog));
    api.getRoleOwners.and.returnValue(
      of([{ key: "identity-service", name: "identity-service" }]),
    );
    api.createRole.and.returnValue(
      of({ id: "new-role", name: "Role" } as Role),
    );
    api.updateRole.and.returnValue(of({ id: "role-1", name: "Role" } as Role));
    TestBed.configureTestingModule({
      imports: [RoleEditDialogComponent],
      providers: [
        { provide: RolesApiService, useValue: api },
        { provide: HIS_HOPE_DIALOG_DATA, useValue: data },
        {
          provide: HisHopeDialogRef,
          useValue: { close: jasmine.createSpy("close") },
        },
        {
          provide: HisHopeToastService,
          useValue: {
            success: jasmine.createSpy("success"),
            error: jasmine.createSpy("error"),
          },
        },
      ],
    });
    return api;
  }

  it("loads catalog, groups permissions and preserves selected role permissions", () => {
    configure({
      id: "role-1",
      name: "Provider",
      permissions: [{ ...catalog[0] }],
    });
    const fixture = TestBed.createComponent(RoleEditDialogComponent);
    fixture.detectChanges();

    const component = fixture.componentInstance;
    expect(component.loadingPermissions).toBeFalse();
    expect(fixture.nativeElement.textContent).toContain("Read clinical");
    expect(
      fixture.nativeElement.querySelectorAll("mat-expansion-panel").length,
    ).toBe(2);
    expect(component.permissionGroups.map((group) => group.name)).toEqual([
      "Billing",
      "Clinical",
    ]);
    expect(component.selectedPermissionCodes).toEqual(
      new Set(["clinical.read"]),
    );
    expect(
      component.isGroupPartiallySelected(component.permissionGroups[1]),
    ).toBeTrue();
  });

  it("sends normalized selected permission codes when creating a role", () => {
    const api = configure();
    const fixture = TestBed.createComponent(RoleEditDialogComponent);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    component.form.name = "Clinical reviewer";
    component.formGroup.patchValue({
      name: "Clinical reviewer",
      riskTier: "elevated",
      owner: "identity-service",
    });
    component.togglePermission("clinical.sign", true);
    component.togglePermission("clinical.read", true);
    component.save();

    expect(api.createRole).toHaveBeenCalledWith(
      jasmine.objectContaining({
        name: "Clinical reviewer",
        riskTier: "elevated",
        permissions: ["clinical.read", "clinical.sign"],
      }),
    );
  });

  it("keeps permission groups expanded for editing and supports collapsing them", () => {
    configure();
    const fixture = TestBed.createComponent(RoleEditDialogComponent);
    fixture.detectChanges();
    const component = fixture.componentInstance;

    expect(component.isGroupExpanded("Clinical")).toBeTrue();
    component.collapseGroup("Clinical");
    expect(component.isGroupExpanded("Clinical")).toBeFalse();
    component.expandGroup("Clinical");
    expect(component.isGroupExpanded("Clinical")).toBeTrue();
  });
});
