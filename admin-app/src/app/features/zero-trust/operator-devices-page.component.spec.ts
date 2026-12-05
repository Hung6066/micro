import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { OperatorDevice, OperatorDeviceList, ZeroTrustApiService } from "../../core/services/zero-trust-api.service";
import { OperatorDevicesPageComponent, isDeviceNotReporting } from "./operator-devices-page.component";

const now = new Date();
const hoursAgo = (hours: number) => new Date(now.getTime() - hours * 3_600_000).toISOString();

const passing: OperatorDevice = {
  id: "11111111-1111-1111-1111-111111111111",
  ownerUserId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
  ownerEmail: "ops@example.com",
  name: "ops-laptop",
  platform: "linux",
  fingerprint: "SHA256:abc",
  enrolledAt: "2026-11-01T00:00:00Z",
  isEnabled: true,
  disabledAt: null,
  lastReportAt: hoursAgo(1),
  postureStatus: "pass",
  postureReasons: [],
  freshPass: true,
  osVersion: "Ubuntu 24.04",
  lastPatchDate: "2026-11-20",
  diskEncryption: true,
  screenLock: true,
  firewall: true,
};
const failing: OperatorDevice = {
  ...passing,
  id: "22222222-2222-2222-2222-222222222222",
  name: "old-mac",
  platform: "macos",
  lastReportAt: hoursAgo(24 * 10),
  postureStatus: "fail",
  postureReasons: ["disk_encryption_off", "patch_too_old"],
  freshPass: false,
  diskEncryption: false,
  firewall: null,
};
const silent: OperatorDevice = {
  ...passing,
  id: "33333333-3333-3333-3333-333333333333",
  ownerEmail: null,
  name: "never-reported",
  isEnabled: false,
  disabledAt: "2026-11-20T00:00:00Z",
  lastReportAt: null,
  postureStatus: null,
  osVersion: null,
  lastPatchDate: null,
  diskEncryption: null,
  screenLock: null,
  firewall: null,
};
const list: OperatorDeviceList = { mode: "Report", maxReportAgeMinutes: 1440, items: [passing, failing, silent] };

const i18nMock = {
  t: (_key: string, fallback?: string, params?: Record<string, string | number>) =>
    Object.entries(params ?? {}).reduce(
      (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
      fallback ?? _key,
    ),
  locale: () => "en",
  formatDate: (value: string) => `date:${value}`,
};

function setup(api: Partial<ZeroTrustApiService>, options: { template?: string; realI18n?: boolean } = {}) {
  const toast = { success: jasmine.createSpy("success") };
  TestBed.configureTestingModule({
    imports: [OperatorDevicesPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: ZeroTrustApiService,
        useValue: {
          getDevices: () => of(list),
          disableDevice: () => of(passing),
          enableDevice: () => of(passing),
          ...api,
        },
      },
      { provide: HisHopeToastService, useValue: toast },
      ...(options.realI18n ? [] : [{ provide: HisHopeI18nService, useValue: i18nMock }]),
    ],
  });
  if (options.template !== undefined) TestBed.overrideComponent(OperatorDevicesPageComponent, { set: { template: options.template } });
  const fixture = TestBed.createComponent(OperatorDevicesPageComponent);
  return { fixture, page: fixture.componentInstance, toast };
}

describe("OperatorDevicesPageComponent", () => {
  it("maps devices to rows with posture text, Yes/No/unknown signals and the owner", () => {
    const { page } = setup({}, { template: "" });
    page.ngOnInit();

    expect(page.rows.length).toBe(3);
    const [pass, fail, none] = page.rows;
    expect(pass["owner"]).toBe("ops@example.com");
    expect(pass["enabled"]).toBe("Yes");
    expect(pass["postureLabel"]).toBe("Pass");
    expect(pass["postureIcon"]).toBe("✓");
    expect(pass["diskEncryption"]).toBe("Yes");
    expect(fail["postureLabel"]).toBe("Fail");
    expect(fail["postureIcon"]).toBe("✕");
    expect(fail["reasons"]).toBe("disk encryption off, patch too old");
    expect(fail["diskEncryption"]).toBe("No");
    expect(fail["firewall"]).toBe("Unknown");
    expect(none["owner"]).toBe(silent.ownerUserId);
    expect(none["enabled"]).toBe("No");
    expect(none["postureLabel"]).toBe("No report");
    expect(none["lastReportText"]).toBe("Never");
    expect(none["osVersion"]).toBe("-");
    expect(none["screenLock"]).toBe("Unknown");
  });

  it("flags devices that never reported or are silent for more than 7 days", () => {
    expect(isDeviceNotReporting(passing, now)).toBeFalse();
    expect(isDeviceNotReporting(failing, now)).toBeTrue();
    expect(isDeviceNotReporting(silent, now)).toBeTrue();
    expect(isDeviceNotReporting({ ...passing, lastReportAt: hoursAgo(24 * 7 - 1) }, now)).toBeFalse();

    const { page } = setup({}, { template: "" });
    page.ngOnInit();
    expect(page.rows.map((row) => row["notReporting"])).toEqual([false, true, true]);
    // Only enabled devices count towards the header warning.
    expect(page.notReportingCount).toBe(1);
  });

  it("renders the table with the posture and not-reporting flags as text", async () => {
    const { fixture } = setup({}, { realI18n: true });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? "";

    expect(text).toContain("ops-laptop");
    expect(text).toContain("old-mac");
    expect(text).toContain("never-reported");
    // The real i18n service runs in its default vi-VN locale.
    expect(text).toContain("Không báo cáo");
    expect(text).toContain("disk encryption off, patch too old");
    expect((fixture.nativeElement as HTMLElement).querySelectorAll(".posture-fail").length).toBeGreaterThan(0);
  });

  it("asks for confirmation, disables the device and reloads", () => {
    const getDevices = jasmine.createSpy("getDevices").and.returnValue(of(list));
    const disableDevice = jasmine.createSpy("disableDevice").and.returnValue(of({ ...passing, isEnabled: false }));
    const { page, toast } = setup({ getDevices, disableDevice }, { template: "" });
    page.ngOnInit();
    expect(getDevices).toHaveBeenCalledTimes(1);

    page.askDisable(page.rows[0]);
    expect(page.confirm.open).toBeTrue();
    expect(page.confirm.message).toContain("ops-laptop");
    expect(disableDevice).not.toHaveBeenCalled();

    page.confirm.confirm();
    expect(disableDevice).toHaveBeenCalledOnceWith(passing.id);
    expect(toast.success).toHaveBeenCalled();
    expect(getDevices).toHaveBeenCalledTimes(2);
    expect(page.busy).toBeFalse();
  });

  it("enables a disabled device and reloads", () => {
    const getDevices = jasmine.createSpy("getDevices").and.returnValue(of(list));
    const enableDevice = jasmine.createSpy("enableDevice").and.returnValue(of(silent));
    const { page } = setup({ getDevices, enableDevice }, { template: "" });
    page.ngOnInit();
    page.askEnable(page.rows[2]);
    page.confirm.confirm();
    expect(enableDevice).toHaveBeenCalledOnceWith(silent.id);
    expect(getDevices).toHaveBeenCalledTimes(2);
  });

  it("explains a step-up refusal instead of a generic error", () => {
    const getDevices = jasmine.createSpy("getDevices").and.returnValue(of(list));
    const { page } = setup(
      {
        getDevices,
        disableDevice: () => throwError(() => new HttpErrorResponse({ status: 403, error: { errorCode: "step_up_required" } })),
      },
      { template: "" },
    );
    page.ngOnInit();
    page.setEnabled(passing.id, false, passing.name);
    expect(page.actionMessage).toContain("fresh MFA sign-in");
    expect(page.forbidden).toBeFalse();
    expect(getDevices).toHaveBeenCalledTimes(1);

    const passkey = page.describeActionError(
      new HttpErrorResponse({ status: 403, error: { errorCode: "passkey_step_up_required" } }),
    );
    expect(passkey).toContain("passkey");
    expect(page.describeActionError(new HttpErrorResponse({ status: 500 }))).toBe("The device could not be changed (HTTP 500).");
  });

  it("shows the no-access state for 403 on load and an error message otherwise", () => {
    const refused = setup({ getDevices: () => throwError(() => new HttpErrorResponse({ status: 403 })) }, { template: "" }).page;
    refused.ngOnInit();
    expect(refused.forbidden).toBeTrue();
    expect(refused.rows).toEqual([]);

    TestBed.resetTestingModule();
    const failed = setup({ getDevices: () => throwError(() => new HttpErrorResponse({ status: 502 })) }, { template: "" }).page;
    failed.ngOnInit();
    expect(failed.forbidden).toBeFalse();
    expect(failed.message).toBe("Unable to load operator devices (HTTP 502).");
  });
});
