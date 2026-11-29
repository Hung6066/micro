import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  AccessReviewInventory,
  AccessReviewPrivilegedAccount,
  ZeroTrustApiService,
} from "../../core/services/zero-trust-api.service";
import {
  AccessReviewInventoryPageComponent,
  accessReviewFlags,
  accessReviewState,
} from "./access-review-inventory-page.component";

const certified: AccessReviewPrivilegedAccount = {
  userId: "11111111-1111-1111-1111-111111111111",
  email: "root@example.com",
  isSuperAdmin: true,
  groups: ["platform-admins", "sre"],
  passkeys: 2,
  hasTotp: true,
  lastLoginAt: "2026-11-28T08:00:00Z",
  reviewsThisQuarter: [
    { status: "pending", decidedAt: null, dueAt: "2026-12-15T00:00:00Z" },
    { status: "certified", decidedAt: "2026-11-02T00:00:00Z", dueAt: "2026-12-15T00:00:00Z" },
  ],
};
const noPasskey: AccessReviewPrivilegedAccount = {
  ...certified,
  userId: "22222222-2222-2222-2222-222222222222",
  email: "ops@example.com",
  isSuperAdmin: false,
  passkeys: 0,
};
const pending: AccessReviewPrivilegedAccount = {
  ...certified,
  userId: "33333333-3333-3333-3333-333333333333",
  email: "dba@example.com",
  reviewsThisQuarter: [{ status: "overdue", decidedAt: null, dueAt: "2026-11-01T00:00:00Z" }],
};
const unreviewed: AccessReviewPrivilegedAccount = {
  ...certified,
  userId: "44444444-4444-4444-4444-444444444444",
  email: "new@example.com",
  groups: [],
  lastLoginAt: null,
  reviewsThisQuarter: [],
};

const inventory: AccessReviewInventory = {
  generatedAt: "2026-11-29T08:00:00Z",
  quarter: "2026-Q4",
  privilegedAccounts: [certified, noPasskey, pending, unreviewed],
  agentRootDevices: [
    { id: "d1", name: "agent-01", clientId: "agent-root-01", isActive: true, addedByEmail: "root@example.com", addedAt: "2026-10-01T00:00:00Z", lastFetchedAt: null },
  ],
  workloadRoles: [{ id: "w1", key: "openship-deployer", audience: "his-hope-services" }],
  liveAgentRootGrants: [{ id: "g1", requestedByEmail: "ops@example.com", approvedByEmail: "root@example.com", validBefore: "2026-11-29T12:00:00Z" }],
  liveBreakGlass: [{ id: "b1", subjectUserId: noPasskey.userId, permissionCode: "admin.users.write", expiresAt: "2026-11-29T10:00:00Z" }],
};

function setup(api: Partial<ZeroTrustApiService>) {
  TestBed.configureTestingModule({
    imports: [AccessReviewInventoryPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: ZeroTrustApiService, useValue: { getAccessReviewInventory: () => of(inventory), ...api } },
      {
        provide: HisHopeI18nService,
        useValue: {
          t: (_key: string, fallback?: string, params?: Record<string, string | number>) =>
            Object.entries(params ?? {}).reduce(
              (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
              fallback ?? _key,
            ),
          locale: () => "en",
        },
      },
    ],
  }).overrideComponent(AccessReviewInventoryPageComponent, { set: { template: "" } });
  return TestBed.createComponent(AccessReviewInventoryPageComponent).componentInstance;
}

describe("AccessReviewInventoryPageComponent", () => {
  it("loads the inventory into one row set per section", () => {
    const getAccessReviewInventory = jasmine.createSpy("getAccessReviewInventory").and.returnValue(of(inventory));
    const page = setup({ getAccessReviewInventory });
    page.ngOnInit();

    expect(getAccessReviewInventory).toHaveBeenCalledTimes(1);
    expect(page.loading).toBeFalse();
    expect(page.accountRows.length).toBe(4);
    expect(page.deviceRows.length).toBe(1);
    expect(page.deviceRows[0]["active"]).toBe("Yes");
    expect(page.workloadRows[0]["key"]).toBe("openship-deployer");
    expect(page.grantRows[0]["approvedByEmail"]).toBe("root@example.com");
    expect(page.breakGlassRows[0]["permissionCode"]).toBe("admin.users.write");

    const root = page.accountRows[0];
    expect(root["email"]).toBe("root@example.com");
    expect(root["superAdmin"]).toBe("Yes");
    expect(root["groups"]).toBe("platform-admins, sre");
    expect(root["totp"]).toBe("Yes");
    expect(root["reviewStatus"]).toBe("Certified");
    expect(page.accountRows[3]["groups"]).toBe("-");
  });

  it("derives the review state: certified wins, then pending or overdue, else none", () => {
    expect(accessReviewState(certified)).toBe("certified");
    expect(accessReviewState(pending)).toBe("pending");
    expect(accessReviewState(unreviewed)).toBe("none");
    expect(accessReviewState({ ...certified, reviewsThisQuarter: [{ status: "rejected", decidedAt: null, dueAt: null }] })).toBe("none");
  });

  it("flags accounts with no passkey or no certified review, with a text reason", () => {
    expect(accessReviewFlags(certified)).toEqual([]);
    expect(accessReviewFlags(noPasskey)).toEqual(["noPasskey"]);
    expect(accessReviewFlags(unreviewed)).toEqual(["notCertified"]);
    expect(accessReviewFlags({ ...unreviewed, passkeys: 0 })).toEqual(["noPasskey", "notCertified"]);

    const page = setup({});
    page.ngOnInit();
    const byEmail = new Map(page.accountRows.map((row) => [row["email"], row]));
    expect(byEmail.get("root@example.com")!["flagged"]).toBeFalse();
    expect(byEmail.get("ops@example.com")!["flagged"]).toBeTrue();
    expect(byEmail.get("ops@example.com")!["flagText"]).toBe("No passkey");
    expect(byEmail.get("dba@example.com")!["flagText"]).toBe("Not certified this quarter");
    expect(byEmail.get("dba@example.com")!["reviewStatus"]).toBe("Pending");
    expect(byEmail.get("new@example.com")!["reviewStatus"]).toBe("None");
    expect(page.flaggedCount).toBe(3);
  });

  it("downloads the loaded response as access-review-<quarter>.json", () => {
    const page = setup({});
    expect(page.downloadFile()).toBeNull();
    page.ngOnInit();

    const file = page.downloadFile()!;
    expect(file.fileName).toBe("access-review-2026-Q4.json");
    expect(JSON.parse(file.content)).toEqual(inventory);

    const anchor = document.createElement("a");
    const click = spyOn(anchor, "click");
    spyOn(document, "createElement").and.returnValue(anchor);
    const createObjectURL = spyOn(URL, "createObjectURL").and.returnValue("blob:inventory");
    const revokeObjectURL = spyOn(URL, "revokeObjectURL");
    page.download();

    expect(anchor.download).toBe("access-review-2026-Q4.json");
    expect(click).toHaveBeenCalledTimes(1);
    const blob = createObjectURL.calls.mostRecent().args[0] as Blob;
    expect(blob.type).toBe("application/json");
    expect(revokeObjectURL).toHaveBeenCalledWith("blob:inventory");
  });

  it("shows an error message for a failed read and the no-access state for 401", () => {
    const failed = setup({ getAccessReviewInventory: () => throwError(() => new HttpErrorResponse({ status: 0 })) });
    failed.ngOnInit();
    expect(failed.message).toBe("Unable to load the access review inventory (HTTP network).");
    expect(failed.forbidden).toBeFalse();
    expect(failed.downloadFile()).toBeNull();

    TestBed.resetTestingModule();
    const refused = setup({ getAccessReviewInventory: () => throwError(() => new HttpErrorResponse({ status: 401 })) });
    refused.ngOnInit();
    expect(refused.forbidden).toBeTrue();
    expect(refused.message).toBe("");
    expect(refused.accountRows).toEqual([]);
  });
});
