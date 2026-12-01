import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { of } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopePermissionService } from "@his-hope/frontend-foundation/auth";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui";
import {
  AccessGovernanceApiService,
  AccessRequest,
} from "../../core/services/access-governance-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { AccessRequestsPageComponent } from "./access-requests-page.component";

const future = new Date(Date.now() + 60 * 60 * 1000).toISOString();
const past = new Date(Date.now() - 60 * 1000).toISOString();

function request(overrides: Partial<AccessRequest> = {}): AccessRequest {
  return {
    id: "11111111-1111-1111-1111-111111111111",
    subjectUserId: "u1",
    requestedBy: "u2",
    roleIdsJson: '["r1"]',
    reason: "Temporary access for the incident",
    status: "approved",
    approvedBy: "u3",
    requestedAt: past,
    decidedAt: past,
    expiresAt: future,
    accessDurationHours: 4,
    grantedRoleIdsJson: '["r1"]',
    accessExpiresAt: future,
    accessRevokedAt: null,
    ...overrides,
  };
}

function setup(canWrite = true) {
  const api = {
    revokeAccessRequest: jasmine
      .createSpy("revokeAccessRequest")
      .and.returnValue(of({ id: request().id, status: "approved" })),
    getUsers: () => of([]),
    getRoles: () => of([]),
    getAccessRequests: () => of([]),
  };
  TestBed.configureTestingModule({
    imports: [AccessRequestsPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: AccessGovernanceApiService, useValue: api },
      { provide: TenantContextService, useValue: { bindTenantReload: () => undefined } },
      { provide: HisHopePermissionService, useValue: { snapshot: () => null, has: () => canWrite } },
      { provide: HisHopeToastService, useValue: { success: () => undefined, error: () => undefined } },
      {
        provide: HisHopeI18nService,
        useValue: { t: (_key: string, fallback?: string) => fallback ?? _key, locale: () => "en" },
      },
    ],
  }).overrideComponent(AccessRequestsPageComponent, { set: { template: "" } });
  const page = TestBed.createComponent(AccessRequestsPageComponent).componentInstance;
  return { page, api };
}

describe("AccessRequestsPageComponent revoke", () => {
  it("offers revoke only for approved, unexpired, unrevoked time-bound grants", () => {
    const { page } = setup();

    expect(page.canRevoke(request())).toBeTrue();
    expect(page.canRevoke(request({ status: "pending" }))).toBeFalse();
    expect(page.canRevoke(request({ status: "rejected" }))).toBeFalse();
    expect(page.canRevoke(request({ accessRevokedAt: past }))).toBeFalse();
    expect(page.canRevoke(request({ accessExpiresAt: past }))).toBeFalse();
    // Legacy approvals have no access window and cannot be revoked here.
    expect(page.canRevoke(request({ accessExpiresAt: null, grantedRoleIdsJson: null }))).toBeFalse();
  });

  it("revokes the request chosen by row", () => {
    const { page, api } = setup();
    page.requests = [request(), request({ id: "22222222-2222-2222-2222-222222222222", status: "pending" })];

    expect(page.canRevokeRow({ id: request().id })).toBeTrue();
    expect(page.canRevokeRow({ id: "22222222-2222-2222-2222-222222222222" })).toBeFalse();
    page.revokeByRow({ id: request().id });

    expect(api.revokeAccessRequest).toHaveBeenCalledOnceWith(request().id);
  });

  it("does not call the API for a grant that is not revocable or without write permission", () => {
    const { page, api } = setup(false);
    page.requests = [request()];

    page.revoke(request({ accessRevokedAt: past }));
    page.revokeByRow({ id: request().id });

    expect(api.revokeAccessRequest).not.toHaveBeenCalled();
  });

  it("shows the access window and revocation columns", () => {
    const { page } = setup();

    const keys = page.columns.map((column) => column.key);

    expect(keys).toContain("accessExpiresAt");
    expect(keys).toContain("accessRevokedAt");
  });
});
