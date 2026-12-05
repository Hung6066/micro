import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopePermissionService } from "@his-hope/frontend-foundation/auth";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { AuthorizationChangeRequest } from "../../core/contracts/admin.contracts";
import {
  AccessGovernanceApiService,
  authorizationChangeApplyPath,
} from "../../core/services/access-governance-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { authorizationChangeApplyState } from "./authorization-change-apply";
import { AuthorizationChangeRequestsPageComponent } from "./authorization-change-requests-page.component";

const approver = "11111111-1111-1111-1111-111111111111";
const now = new Date("2026-12-02T10:00:00Z");

function request(overrides: Partial<AuthorizationChangeRequest> = {}): AuthorizationChangeRequest {
  return {
    id: "aaaaaaaa-0000-0000-0000-000000000001",
    resourceType: "Role",
    resourceId: "bbbbbbbb-0000-0000-0000-000000000002",
    action: "role.publish",
    requestedBy: "cccccccc-0000-0000-0000-000000000003",
    reason: "Role template publish requires independent approval.",
    status: "approved",
    approvedBy: approver,
    requestedAt: "2026-12-02T08:00:00Z",
    decidedAt: "2026-12-02T09:00:00Z",
    expiresAt: "2026-12-03T08:00:00Z",
    ...overrides,
  };
}

describe("authorizationChangeApplyPath", () => {
  const query = "?changeRequestId=aaaaaaaa-0000-0000-0000-000000000001";
  const roleId = "bbbbbbbb-0000-0000-0000-000000000002";

  it("re-runs each supported action with the change request id", () => {
    expect(authorizationChangeApplyPath(request({ action: "role.update" }))).toBe(`/roles/${roleId}/apply-update${query}`);
    expect(authorizationChangeApplyPath(request({ action: "role.publish" }))).toBe(`/roles/${roleId}/publish${query}`);
    expect(authorizationChangeApplyPath(request({ action: "role.rollback" }))).toBe(`/roles/${roleId}/rollback${query}`);
    expect(authorizationChangeApplyPath(request({ resourceType: "AuthorizationPolicy", action: "policy.publish" })))
      .toBe(`/iam/policies/${roleId}/publish${query}`);
    expect(authorizationChangeApplyPath(request({ resourceType: "AuthorizationPolicy", action: "policy.rollback" })))
      .toBe(`/iam/policies/${roleId}/rollback${query}`);
  });

  it("refuses unknown or mismatched resource/action pairs", () => {
    expect(authorizationChangeApplyPath(request({ action: "role.delete" }))).toBeNull();
    expect(authorizationChangeApplyPath(request({ resourceType: "AuthorizationPolicy", action: "role.publish" }))).toBeNull();
    expect(authorizationChangeApplyPath(request({ resourceType: "User", action: "policy.publish" }))).toBeNull();
  });
});

describe("authorizationChangeApplyState", () => {
  it("offers Apply only to the approver of an approved, unexpired, unapplied request", () => {
    expect(authorizationChangeApplyState(request(), approver, now)).toBe("apply");
    expect(authorizationChangeApplyState(request(), approver.toUpperCase(), now)).toBe("apply");
  });

  it("explains instead of offering Apply to anyone else", () => {
    expect(authorizationChangeApplyState(request(), "dddddddd-0000-0000-0000-000000000004", now)).toBe("not-approver");
    expect(authorizationChangeApplyState(request({ requestedBy: approver, approvedBy: "x" }), approver, now)).toBe("not-approver");
    expect(authorizationChangeApplyState(request(), undefined, now)).toBe("not-approver");
  });

  it("does not offer Apply after expiry, once applied, or before approval", () => {
    expect(authorizationChangeApplyState(request({ expiresAt: "2026-12-02T09:59:59Z" }), approver, now)).toBe("expired");
    expect(authorizationChangeApplyState(request({ status: "executed", executedAt: "2026-12-02T09:30:00Z" }), approver, now)).toBe("executed");
    expect(authorizationChangeApplyState(request({ executedAt: "2026-12-02T09:30:00Z" }), approver, now)).toBe("executed");
    expect(authorizationChangeApplyState(request({ status: "pending", approvedBy: undefined }), approver, now)).toBe("none");
    expect(authorizationChangeApplyState(request({ status: "rejected" }), approver, now)).toBe("none");
    expect(authorizationChangeApplyState(request({ action: "role.delete" }), approver, now)).toBe("unsupported");
  });
});

describe("AuthorizationChangeRequestsPageComponent apply", () => {
  // Pin the clock to the fixtures' "now"; the page checks expiry against Date.now().
  beforeEach(() => {
    jasmine.clock().install();
    jasmine.clock().mockDate(now);
  });
  afterEach(() => jasmine.clock().uninstall());

  function setup(api: Partial<AccessGovernanceApiService>, userId = approver) {
    TestBed.configureTestingModule({
      imports: [AuthorizationChangeRequestsPageComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: AccessGovernanceApiService, useValue: { getAuthorizationChangeRequests: () => of([]), ...api } },
        { provide: TenantContextService, useValue: { bindTenantReload: () => undefined } },
        { provide: HisHopePermissionService, useValue: { snapshot: () => ({ userId, permissions: [] }), has: () => true } },
        { provide: HisHopeToastService, useValue: { success: () => undefined, error: () => undefined } },
        {
          provide: HisHopeI18nService,
          useValue: { t: (_key: string, fallback?: string) => fallback ?? _key, locale: () => "en" },
        },
      ],
    }).overrideComponent(AuthorizationChangeRequestsPageComponent, { set: { template: "" } });
    const page = TestBed.createComponent(AuthorizationChangeRequestsPageComponent).componentInstance;
    page.requests = [request()];
    return page;
  }

  it("shows Apply to the approver and executes the stored change", () => {
    const apply = jasmine.createSpy("apply").and.returnValue(of({}));
    const reload = jasmine.createSpy("reload").and.returnValue(
      of([request({ status: "executed", executedAt: "2026-12-02T10:00:01Z" })]),
    );
    const page = setup({ applyAuthorizationChangeRequest: apply, getAuthorizationChangeRequests: reload });

    expect(page.applyState(page.rows[0])).toBe("apply");
    page.applyByRow(page.rows[0]);

    expect(apply).toHaveBeenCalledOnceWith(jasmine.objectContaining({ id: request().id, action: "role.publish" }));
    expect(reload).toHaveBeenCalled();
    expect(page.requests[0].status).toBe("executed");
    expect(page.applyState(page.rows[0])).toBe("executed");
  });

  it("does not call the API for a viewer who did not approve the request", () => {
    const apply = jasmine.createSpy("apply").and.returnValue(of({}));
    const page = setup({ applyAuthorizationChangeRequest: apply }, "dddddddd-0000-0000-0000-000000000004");

    expect(page.applyState(page.rows[0])).toBe("not-approver");
    page.applyByRow(page.rows[0]);

    expect(apply).not.toHaveBeenCalled();
  });

  it("explains fresh-MFA refusals clearly", () => {
    const stepUp = new HttpErrorResponse({ status: 403, error: { errorCode: "step_up_required" } });
    const page = setup({ applyAuthorizationChangeRequest: () => throwError(() => stepUp) });

    page.applyByRow(page.rows[0]);

    expect(page.error).toContain("fresh MFA sign-in");
    expect(page.describeApplyError(new HttpErrorResponse({ status: 403, error: { errorCode: "passkey_step_up_required" } })))
      .toContain("fresh passkey sign-in");
    expect(page.describeApplyError(new HttpErrorResponse({ status: 409, error: { errorCode: "authorization_change_not_approved" } })))
      .toContain("no longer applicable");
  });
});
