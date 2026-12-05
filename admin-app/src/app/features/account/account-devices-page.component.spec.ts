import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { Router } from "@angular/router";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { AccountDevice, AccountDevicesApiService } from "../../core/services/account-devices-api.service";
import { AccountDevicesPageComponent } from "./account-devices-page.component";

const now = Date.now();
const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();

const current: AccountDevice = {
  id: "11111111-1111-1111-1111-111111111111",
  name: "Work laptop",
  browser: "Chrome 131",
  os: "Windows 11",
  deviceType: "desktop",
  firstSeenAt: "2026-11-01T00:00:00Z",
  lastSeenAt: minutesAgo(1),
  lastIpMasked: "203.0.113.x",
  approximateLocation: "Hà Nội, VN",
  trusted: true,
  isCurrent: true,
  activeSessions: 2,
};
const phone: AccountDevice = {
  ...current,
  id: "22222222-2222-2222-2222-222222222222",
  name: "Phone",
  browser: "Safari",
  os: null,
  lastSeenAt: minutesAgo(180),
  lastIpMasked: null,
  approximateLocation: null,
  trusted: false,
  isCurrent: false,
  activeSessions: 0,
};

const i18nMock = {
  t: (_key: string, fallback?: string, params?: Record<string, string | number>) =>
    Object.entries(params ?? {}).reduce(
      (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
      fallback ?? _key,
    ),
  locale: () => "en",
  formatDate: (value: string) => `date:${value}`,
};

function setup(api: Partial<AccountDevicesApiService> = {}, options: { realI18n?: boolean } = {}) {
  const toast = { success: jasmine.createSpy("success") };
  const router = { navigateByUrl: jasmine.createSpy("navigateByUrl").and.resolveTo(true) };
  const apiMock: Record<"getDevices" | "renameDevice" | "signOutDevice" | "forgetDevice", jasmine.Spy> = {
    getDevices: jasmine.createSpy("getDevices").and.returnValue(of([phone, current])),
    renameDevice: jasmine.createSpy("renameDevice").and.returnValue(of(undefined)),
    signOutDevice: jasmine.createSpy("signOutDevice").and.returnValue(of(undefined)),
    forgetDevice: jasmine.createSpy("forgetDevice").and.returnValue(of(undefined)),
  };
  for (const [name, impl] of Object.entries(api)) {
    apiMock[name as keyof typeof apiMock].and.callFake(impl as (...args: unknown[]) => unknown);
  }
  TestBed.configureTestingModule({
    imports: [AccountDevicesPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: AccountDevicesApiService, useValue: apiMock },
      { provide: HisHopeToastService, useValue: toast },
      { provide: Router, useValue: router },
      ...(options.realI18n ? [] : [{ provide: HisHopeI18nService, useValue: i18nMock }]),
    ],
  });
  TestBed.overrideComponent(AccountDevicesPageComponent, { set: { template: "" } });
  const fixture = TestBed.createComponent(AccountDevicesPageComponent);
  return { fixture, page: fixture.componentInstance, toast, router, api: apiMock };
}

describe("AccountDevicesPageComponent", () => {
  it("lists the current device first with fallbacks for unknown location, IP and OS", () => {
    const { page } = setup();
    page.ngOnInit();

    expect(page.loaded).toBeTrue();
    expect(page.rows.map((row) => row["name"])).toEqual(["Work laptop", "Phone"]);
    const [here, other] = page.rows;
    expect(here["isCurrent"]).toBeTrue();
    expect(here["trusted"]).toBeTrue();
    expect(here["browserOs"]).toBe("Chrome 131 · Windows 11");
    expect(here["location"]).toBe("Hà Nội, VN");
    expect(here["ip"]).toBe("203.0.113.x");
    expect(here["activeSessions"]).toBe(2);
    expect(here["lastSeenText"]).toBe("1 minute ago");
    expect(other["browserOs"]).toBe("Safari");
    expect(other["location"]).toBe("Unknown");
    expect(other["ip"]).toBe("-");
    expect(other["lastSeenText"]).toBe("3 hours ago");
  });

  it("shows an error message with the HTTP status when the list fails", () => {
    const { page } = setup({
      getDevices: () => throwError(() => new HttpErrorResponse({ status: 500 })),
    });
    page.ngOnInit();

    expect(page.loaded).toBeFalse();
    expect(page.message).toBe("Unable to load your devices (HTTP 500).");
  });

  it("renames a device inline with the trimmed name", () => {
    const { page, api, toast } = setup();
    page.ngOnInit();
    page.startRename(page.rows[1]);
    expect(page.editingId).toBe(phone.id);
    expect(page.editName).toBe("Phone");

    page.onNameInput({ target: { value: "  Personal phone " } } as unknown as Event);
    page.saveRename();

    expect(api.renameDevice).toHaveBeenCalledOnceWith(phone.id, "Personal phone");
    expect(page.editingId).toBeNull();
    expect(page.rows.find((row) => row["id"] === phone.id)?.["name"]).toBe("Personal phone");
    expect(toast.success).toHaveBeenCalled();
  });

  it("rejects an empty or too long name without calling the API", () => {
    const { page, api } = setup();
    page.ngOnInit();
    page.startRename(page.rows[1]);

    page.editName = "   ";
    page.saveRename();
    expect(page.renameError).toBe("Enter a name of 1 to 80 characters.");

    page.editName = "x".repeat(81);
    page.saveRename();
    expect(page.renameError).toBe("Enter a name of 1 to 80 characters.");
    expect(api.renameDevice).not.toHaveBeenCalled();
    expect(page.editingId).toBe(phone.id);
  });

  it("asks before signing out another device, then reloads without leaving the page", () => {
    const { page, api, router, toast } = setup();
    page.ngOnInit();
    api.getDevices.calls.reset();

    page.askSignOut(page.rows[1]);
    expect(page.confirm.open).toBeTrue();
    expect(page.confirm.message).toBe("Sign out 'Phone'? Every session on that device ends and it is no longer trusted.");
    expect(api.signOutDevice).not.toHaveBeenCalled();

    page.confirm.confirm();
    expect(api.signOutDevice).toHaveBeenCalledOnceWith(phone.id);
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(api.getDevices).toHaveBeenCalledTimes(1);
    expect(toast.success).toHaveBeenCalled();
  });

  it("does nothing when the sign-out confirm is cancelled", () => {
    const { page, api } = setup();
    page.ngOnInit();
    page.askSignOut(page.rows[1]);
    page.confirm.cancel();

    expect(page.confirm.open).toBeFalse();
    expect(api.signOutDevice).not.toHaveBeenCalled();
  });

  it("warns that signing out the current device signs you out here and then goes to login", () => {
    const { page, api, router } = setup();
    page.ngOnInit();

    page.askSignOut(page.rows[0]);
    expect(page.confirm.message).toContain("also signs you out here");

    page.confirm.confirm();
    expect(api.signOutDevice).toHaveBeenCalledOnceWith(current.id);
    expect(router.navigateByUrl).toHaveBeenCalledOnceWith("/auth/login");
  });

  it("stays on the page and shows the error when signing out the current device fails", () => {
    const { page, router } = setup({
      signOutDevice: () => throwError(() => new HttpErrorResponse({ status: 503 })),
    });
    page.ngOnInit();
    page.askSignOut(page.rows[0]);
    page.confirm.confirm();

    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(page.actionMessage).toBe("The device could not be changed (HTTP 503).");
    expect(page.busy).toBeFalse();
  });

  it("forgets a device after confirmation and removes it from the list", () => {
    const { page, api } = setup();
    page.ngOnInit();

    page.askForget(page.rows[1]);
    expect(page.confirm.open).toBeTrue();
    page.confirm.confirm();

    expect(api.forgetDevice).toHaveBeenCalledOnceWith(phone.id);
    expect(page.rows.map((row) => row["id"])).toEqual([current.id]);
  });

  it("renders the empty state with the real template", async () => {
    const { fixture } = setupWithTemplate([]);
    fixture.detectChanges();
    await fixture.whenStable();
    // The real i18n service runs in its default vi-VN locale.
    expect(fixture.nativeElement.textContent).toContain("hãy đăng xuất rồi đăng nhập lại để thêm thiết bị này");
  });

  it("renders the current-device and trusted badges with the real template", async () => {
    const { fixture } = setupWithTemplate([current, phone]);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const text: string = fixture.nativeElement.textContent;
    expect(text).toContain("Work laptop");
    expect(text).toContain("Thiết bị này");
    expect(text).toContain("Đáng tin cậy");
    expect(text).toContain("Chưa tin cậy");
  });
});

function setupWithTemplate(devices: AccountDevice[]) {
  TestBed.configureTestingModule({
    imports: [AccountDevicesPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: AccountDevicesApiService,
        useValue: { getDevices: () => of(devices) },
      },
      { provide: HisHopeToastService, useValue: { success: () => 0 } },
      { provide: Router, useValue: { navigateByUrl: () => Promise.resolve(true) } },
    ],
  });
  const fixture = TestBed.createComponent(AccountDevicesPageComponent);
  return { fixture, page: fixture.componentInstance };
}
