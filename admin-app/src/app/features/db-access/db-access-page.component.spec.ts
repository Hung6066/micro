import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { Router } from "@angular/router";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  DbAccessApiService,
  DbAccessCatalog,
  DbAccessDatabase,
  DbAccessGrant,
  DbAccessLevelPolicy,
} from "../../core/services/db-access-api.service";
import { DbAccessPageComponent } from "./db-access-page.component";

function policies(overrides: Partial<Record<string, Partial<DbAccessLevelPolicy>>> = {}): DbAccessLevelPolicy[] {
  return (["read", "read-unmasked", "write", "ddl"] as const).map((level) => ({
    level,
    allowed: true,
    requiredApprovals: 1,
    maxMinutes: 120,
    requiresTicket: false,
    requiresPasskey: false,
    breakGlass: false,
    selfService: false,
    ...(overrides[level] ?? {}),
  }));
}

function database(overrides: Partial<DbAccessDatabase> = {}): DbAccessDatabase {
  return {
    id: "db-1",
    name: "osdb_bf422962c66fb81ed15531d03a46af77",
    displayName: "ContentService",
    service: "contentservice",
    dataClass: "sensitive",
    approverGroupKey: "openship-db-approvers",
    isActive: true,
    policies: policies(),
    myOpenGrant: null,
    ...overrides,
  };
}

function grant(overrides: Partial<DbAccessGrant> = {}): DbAccessGrant {
  return {
    id: "g-1",
    databaseId: "db-1",
    db: "osdb_bf422962c66fb81ed15531d03a46af77",
    dataClass: "sensitive",
    level: "read",
    export: false,
    reason: "Investigate duplicate leads",
    ticketRef: null,
    durationMinutes: 60,
    requiredApprovals: 1,
    requiresPasskey: false,
    breakGlass: false,
    approverGroupKey: "openship-db-approvers",
    status: "pending",
    requestedBy: "u-1",
    requestedByEmail: "a@example.test",
    requestedAt: "2026-11-30T01:00:00Z",
    pendingUntil: "2026-11-30T02:00:00Z",
    activatedAt: null,
    expiresAt: null,
    closedByEmail: null,
    closedAt: null,
    closeReason: null,
    approvals: [],
    requestedByMe: true,
    canDecide: false,
    remainingMinutes: 0,
    ...overrides,
  };
}

function catalogOf(databases: DbAccessDatabase[], overrides: Partial<DbAccessCatalog> = {}): DbAccessCatalog {
  return {
    enabled: true,
    exportEnabled: false,
    isApprover: false,
    isSuperAdmin: false,
    isReader: false,
    databases,
    ...overrides,
  };
}

function setup(api: Partial<DbAccessApiService>, navigate = jasmine.createSpy("navigate")) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [DbAccessPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: DbAccessApiService,
        useValue: {
          catalog: () => of(catalogOf([database()])),
          grants: () => of([]),
          audit: () => of([]),
          classification: () => of([]),
          classificationChanges: () => of([]),
          ...api,
        },
      },
      { provide: Router, useValue: { navigate } },
      {
        provide: HisHopeI18nService,
        useValue: { t: (_key: string, fallback?: string) => fallback ?? _key, locale: () => "en" },
      },
    ],
  }).overrideComponent(DbAccessPageComponent, { set: { template: "" } });
  const fixture = TestBed.createComponent(DbAccessPageComponent);
  fixture.componentInstance.ngOnInit();
  return fixture.componentInstance;
}

describe("DbAccessPageComponent", () => {
  it("preselects the first requestable database and explains the policy", () => {
    const page = setup({});
    expect(page.form.controls.databaseId.value).toBe("db-1");
    expect(page.policy?.requiredApprovals).toBe(1);
    expect(page.policyText(page.policy!)).toContain("Needs 1 approver(s)");
    expect(page.policyText(page.policy!)).toContain("At most 120 minutes");
  });

  it("needs a reason, a duration within the policy and a ticket when the policy asks", () => {
    const secret = database({
      id: "db-s",
      dataClass: "secret",
      policies: policies({ write: { requiresTicket: true, requiresPasskey: true, maxMinutes: 30, requiredApprovals: 2 } }),
    });
    const page = setup({ catalog: () => of(catalogOf([secret])) });
    page.form.patchValue({ level: "write", durationMinutes: 30, reason: "short" });
    expect(page.canSubmit).toBeFalse();
    page.form.patchValue({ reason: "Fix one broken account row" });
    expect(page.canSubmit).toBeFalse(); // ticket missing
    page.form.patchValue({ ticketRef: "INC-2041" });
    expect(page.canSubmit).toBeTrue();
    page.form.patchValue({ durationMinutes: 31 });
    expect(page.canSubmit).toBeFalse();
    expect(page.policyText(page.policy!)).toContain("passkey");
  });

  it("sends the request without export unless export is enabled", () => {
    const request = jasmine.createSpy("request").and.returnValue(of(grant()));
    const page = setup({ request });
    page.form.patchValue({ level: "read", durationMinutes: 60, reason: "Investigate duplicate leads", export: true });
    page.submit();
    expect(request).toHaveBeenCalledWith({
      databaseId: "db-1",
      level: "read",
      durationMinutes: 60,
      reason: "Investigate duplicate leads",
      ticketRef: null,
      export: false,
    });
  });

  it("hides databases with an open grant from the request form and offers the console on an active one", () => {
    const navigate = jasmine.createSpy("navigate");
    const active = database({ myOpenGrant: grant({ status: "active", id: "g-9" }) });
    const page = setup({ catalog: () => of(catalogOf([active, database({ id: "db-2", displayName: "Commerce" })])) }, navigate);
    expect(page.requestableDatabases.map((db) => db.id)).toEqual(["db-2"]);
    expect(page.catalogRows[0]["consoleGrantId"]).toBe("g-9");
    page.openConsole("g-9");
    expect(navigate).toHaveBeenCalledWith(["/iam/db-access/console", "g-9"]);
  });

  it("approves with the comment and revokes only open grants", () => {
    const approve = jasmine.createSpy("approve").and.returnValue(of(grant({ status: "active" })));
    const page = setup({
      approve,
      catalog: () => of(catalogOf([database()], { isApprover: true })),
      grants: () => of([grant({ canDecide: true, requestedByMe: false })]),
    });
    page.comment.setValue("ok for the incident");
    page.approve(page.grantRows[0]);
    expect(approve).toHaveBeenCalledWith("g-1", "ok for the incident");
    expect(page.canRevoke({ status: "active", requestedByMe: false })).toBeTrue();
    expect(page.canRevoke({ status: "expired", requestedByMe: true })).toBeFalse();
    expect(page.grantRows[0]["approvalsText"]).toBe("0/1");
  });

  it("loads the approvals tab for approvers", () => {
    const grants = jasmine.createSpy("grants").and.returnValue(of([]));
    const page = setup({ grants, catalog: () => of(catalogOf([database()], { isApprover: true })) });
    page.onTab(1);
    expect(grants).toHaveBeenCalledWith("approvals");
    page.onTab(2);
    expect(grants).toHaveBeenCalledWith("all");
  });

  it("explains four-eyes, passkey and open-grant refusals", () => {
    const page = setup({});
    const error = (errorCode: string, status = 403) =>
      new HttpErrorResponse({ status, error: { errorCode } });
    expect(page.describe(error("db_access_self_approval"))).toContain("another approver");
    expect(page.describe(error("passkey_step_up_required"))).toContain("passkey");
    expect(page.describe(error("db_access_grant_open", 409))).toContain("revoke it first");
    expect(
      page.describe(new HttpErrorResponse({ status: 400, error: { errors: { ticketRef: ["Ticket needed."] } } })),
    ).toBe("Ticket needed.");
  });

  it("shows the request error from the server", () => {
    const page = setup({
      request: () => throwError(() => new HttpErrorResponse({ status: 403, error: { errorCode: "step_up_required" } })),
    });
    page.form.patchValue({ level: "read", durationMinutes: 60, reason: "Investigate duplicate leads" });
    page.submit();
    expect(page.message).toContain("fresh MFA");
    expect(page.busy).toBeFalse();
  });

  it("proposes a masking change only with valid identifiers and a reason", () => {
    const proposeClassification = jasmine.createSpy("propose").and.returnValue(of({}));
    const page = setup({ proposeClassification, catalog: () => of(catalogOf([database()], { isApprover: true })) });
    page.maskForm.patchValue({ table: "leads", column: "phone; drop", reason: "Phone numbers are personal data" });
    expect(page.canProposeMask).toBeFalse();
    page.maskForm.patchValue({ column: "phone", mask: "partial" });
    expect(page.canProposeMask).toBeTrue();
    page.proposeMask();
    expect(proposeClassification).toHaveBeenCalledWith(
      jasmine.objectContaining({ db: "osdb_bf422962c66fb81ed15531d03a46af77", table: "leads", column: "phone", mask: "partial" }),
    );
  });

  describe("tenant-scoped grants (section 20)", () => {
    const tenantDb = () =>
      database({
        id: "db-t",
        dataClass: "internal",
        tenantRls: true,
        policies: policies({ read: { requiredApprovals: 0, selfService: true, maxMinutes: 240 } }),
        crossTenantPolicies: policies({
          read: { requiredApprovals: 2, maxMinutes: 60, requiresTicket: true, breakGlass: true },
          ddl: { requiredApprovals: 2, maxMinutes: 60, requiresTicket: true, breakGlass: true },
        }),
      });
    const tenants = [
      { key: "manufacturing", displayName: "Manufacturing" },
      { key: "retail", displayName: "Retail" },
    ];

    it("starts on the first tenant and sends it with the request", () => {
      const request = jasmine.createSpy("request").and.returnValue(of(grant()));
      const page = setup({ request, catalog: () => of(catalogOf([tenantDb()], { tenants })) });
      expect(page.tenantScoped).toBeTrue();
      expect(page.form.controls.tenantKey.value).toBe("manufacturing");
      expect(page.isCrossTenantRequest).toBeFalse();
      expect(page.policy?.selfService).toBeTrue();
      page.form.patchValue({ tenantKey: "retail", durationMinutes: 60, reason: "Check one tenant's orders" });
      expect(page.canSubmit).toBeTrue();
      page.submit();
      expect(request).toHaveBeenCalledWith(jasmine.objectContaining({ databaseId: "db-t", level: "read", tenantKey: "retail" }));
    });

    it("treats all tenants as cross-tenant break-glass: its policy, a ticket and no tenant sent", () => {
      const request = jasmine.createSpy("request").and.returnValue(of(grant()));
      const page = setup({ request, catalog: () => of(catalogOf([tenantDb()], { tenants })) });
      page.form.patchValue({ tenantKey: page.crossTenantValue, durationMinutes: 60, reason: "Compare every tenant" });
      expect(page.isCrossTenantRequest).toBeTrue();
      expect(page.policy).toEqual(jasmine.objectContaining({ requiredApprovals: 2, requiresTicket: true, breakGlass: true }));
      expect(page.policyText(page.policy!)).toContain("Cross-tenant");
      expect(page.canSubmit).toBeFalse(); // ticket missing
      page.form.patchValue({ durationMinutes: 61, ticketRef: "INC-42" });
      expect(page.canSubmit).toBeFalse(); // over 60 minutes
      page.form.patchValue({ durationMinutes: 60 });
      expect(page.canSubmit).toBeTrue();
      page.submit();
      const sent = request.calls.mostRecent().args[0];
      expect(sent.ticketRef).toBe("INC-42");
      expect("tenantKey" in sent).toBeFalse();
    });

    it("never sends a tenant with ddl and uses the cross-tenant policy for it", () => {
      const request = jasmine.createSpy("request").and.returnValue(of(grant()));
      const page = setup({ request, catalog: () => of(catalogOf([tenantDb()], { tenants })) });
      page.form.patchValue({ level: "ddl", durationMinutes: 30, reason: "Add an index", ticketRef: "INC-7" });
      expect(page.tenantScoped).toBeFalse();
      expect(page.isCrossTenantRequest).toBeTrue();
      expect(page.policy?.requiresTicket).toBeTrue();
      page.submit();
      expect("tenantKey" in request.calls.mostRecent().args[0]).toBeFalse();
    });

    it("does not show a tenant on a database without tenant RLS", () => {
      const page = setup({ catalog: () => of(catalogOf([database()], { tenants })) });
      expect(page.tenantScoped).toBeFalse();
      expect(page.isCrossTenantRequest).toBeFalse();
      expect(page.selectedTenantKey).toBeNull();
    });

    it("shows the tenant or cross-tenant prominently in the grant lists", () => {
      const page = setup({
        catalog: () => of(catalogOf([tenantDb()], { tenants, isApprover: true })),
        grants: () =>
          of([
            grant({ id: "g-a", tenantKey: "manufacturing" }),
            grant({ id: "g-b", crossTenant: true, breakGlass: true }),
            grant({ id: "g-c", tenantKey: "gone-tenant" }),
            grant({ id: "g-d" }),
          ]),
      });
      expect(page.grantRows.map((r) => r["tenantText"])).toEqual([
        "Manufacturing (manufacturing)",
        "Cross-tenant (all tenants)",
        "gone-tenant",
        "",
      ]);
      expect(page.grantRows[1]["crossTenant"]).toBeTrue();
      expect(page.grantColumns.map((c) => c.key)).toContain("tenantText");
    });

    it("explains a tenant the user cannot act for", () => {
      const page = setup({});
      expect(
        page.describe(new HttpErrorResponse({ status: 403, error: { errorCode: "db_access_tenant_not_allowed" } })),
      ).toContain("cannot act for this tenant");
    });

    it("sends the tenant RLS flag when a super admin adds a database", () => {
      const addDatabase = jasmine.createSpy("addDatabase").and.returnValue(of({}));
      const page = setup({ addDatabase, catalog: () => of(catalogOf([database()], { isSuperAdmin: true })) });
      page.databaseForm.patchValue({ name: "osdb_shared", displayName: "Shared tier", dataClass: "internal", tenantRls: true });
      page.addDatabase();
      expect(addDatabase).toHaveBeenCalledWith(jasmine.objectContaining({ name: "osdb_shared", tenantRls: true }));
    });
  });
});
