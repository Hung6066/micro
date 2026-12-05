import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { AccessReviewMinutes, ZeroTrustApiService } from "../../core/services/zero-trust-api.service";
import { AccessReviewMinutesSectionComponent } from "./access-review-minutes-section.component";

const digest = "a".repeat(64);
const newDigest = "b".repeat(64);
const canonicalJson = '{"schema":"hishope-access-review-minutes-v1","quarter":"2026-Q4"}';

const minutes: AccessReviewMinutes = {
  quarter: "2026-Q4",
  quarterStart: "2026-10-01T00:00:00Z",
  quarterEnd: "2027-01-01T00:00:00Z",
  generatedAt: "2026-11-29T08:00:00Z",
  digestAlgorithm: "sha256(utf8(canonicalJson))",
  digest,
  canonicalJson,
  content: JSON.parse(canonicalJson),
  signOffs: [
    { id: "s1", quarter: "2026-Q4", signedBy: "u1", signedByEmail: "root@example.com", signedAt: "2026-11-20T00:00:00Z", digest: "c".repeat(64), matchesCurrent: false },
    { id: "s2", quarter: "2026-Q4", signedBy: "u2", signedByEmail: "sec@example.com", signedAt: "2026-11-28T00:00:00Z", digest, matchesCurrent: true },
  ],
};

const i18nMock = {
  t: (_key: string, fallback?: string, params?: Record<string, string | number>) =>
    Object.entries(params ?? {}).reduce(
      (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
      fallback ?? _key,
    ),
  locale: () => "en",
};

function setup(api: Partial<ZeroTrustApiService>, options: { template?: string; realI18n?: boolean } = {}) {
  const toast = { success: jasmine.createSpy("success") };
  TestBed.configureTestingModule({
    imports: [AccessReviewMinutesSectionComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: ZeroTrustApiService,
        useValue: {
          getAccessReviewMinutes: () => of(minutes),
          signOffAccessReviewMinutes: () => of(minutes.signOffs[1]),
          ...api,
        },
      },
      { provide: HisHopeToastService, useValue: toast },
      ...(options.realI18n ? [] : [{ provide: HisHopeI18nService, useValue: i18nMock }]),
    ],
  });
  if (options.template !== undefined)
    TestBed.overrideComponent(AccessReviewMinutesSectionComponent, { set: { template: options.template } });
  const fixture = TestBed.createComponent(AccessReviewMinutesSectionComponent);
  return { fixture, page: fixture.componentInstance, toast };
}

const conflict = (errorCode: string) => new HttpErrorResponse({ status: 409, error: { errorCode } });

describe("AccessReviewMinutesSectionComponent", () => {
  it("renders the quarter, the digest and flags sign-offs that no longer match", async () => {
    const { fixture } = setup({}, { realI18n: true });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain("2026-Q4");
    expect(element.querySelector('[data-testid="minutes-digest"]')?.textContent?.trim()).toBe(digest);
    expect(element.textContent).toContain("root@example.com");
    // The real i18n service runs in its default vi-VN locale.
    expect(element.textContent).toContain("Nội dung đã thay đổi sau khi ký");
    expect(element.textContent).toContain("Khớp");
  });

  it("maps sign-offs to rows with a text match flag", () => {
    const { page } = setup({}, { template: "" });
    page.ngOnInit();
    expect(page.rows.map((row) => row["matchText"])).toEqual(["Content changed after signing", "Matches"]);
  });

  it("confirms with the digest, signs the quarter and reloads", () => {
    const getAccessReviewMinutes = jasmine.createSpy("getAccessReviewMinutes").and.returnValue(of(minutes));
    const signOffAccessReviewMinutes = jasmine.createSpy("signOff").and.returnValue(of(minutes.signOffs[1]));
    const { page, toast } = setup({ getAccessReviewMinutes, signOffAccessReviewMinutes }, { template: "" });
    page.ngOnInit();
    expect(getAccessReviewMinutes.calls.mostRecent().args[0]).toBeUndefined();

    page.askSignOff();
    expect(page.confirm.open).toBeTrue();
    expect(page.confirm.message).toContain(digest);
    expect(page.confirm.message).toContain("2026-Q4");
    expect(signOffAccessReviewMinutes).not.toHaveBeenCalled();

    page.confirm.confirm();
    expect(signOffAccessReviewMinutes).toHaveBeenCalledOnceWith("2026-Q4", digest);
    expect(toast.success).toHaveBeenCalled();
    expect(getAccessReviewMinutes).toHaveBeenCalledTimes(2);
    expect(getAccessReviewMinutes.calls.mostRecent().args[0]).toBe("2026-Q4");
    expect(page.notice).toBe("");
  });

  it("reloads and says the content changed on minutes_changed", () => {
    const changed: AccessReviewMinutes = { ...minutes, digest: newDigest };
    const getAccessReviewMinutes = jasmine.createSpy("getAccessReviewMinutes").and.returnValues(of(minutes), of(changed));
    const { page } = setup(
      { getAccessReviewMinutes, signOffAccessReviewMinutes: () => throwError(() => conflict("minutes_changed")) },
      { template: "" },
    );
    page.ngOnInit();
    page.signOff("2026-Q4", digest);

    expect(page.notice).toContain("The minutes changed");
    expect(getAccessReviewMinutes).toHaveBeenCalledTimes(2);
    expect(page.minutes?.digest).toBe(newDigest);
    expect(page.busy).toBeFalse();
  });

  it("explains already_signed_off and the step-up refusals", () => {
    const { page } = setup(
      { signOffAccessReviewMinutes: () => throwError(() => conflict("already_signed_off")) },
      { template: "" },
    );
    page.ngOnInit();
    page.signOff("2026-Q4", digest);
    expect(page.notice).toBe("You have already signed off this quarter.");

    expect(page.describeSignOffError(new HttpErrorResponse({ status: 403, error: { errorCode: "step_up_required" } })))
      .toContain("fresh MFA sign-in");
    expect(page.describeSignOffError(new HttpErrorResponse({ status: 403, error: { errorCode: "passkey_step_up_required" } })))
      .toContain("passkey");
    expect(page.describeSignOffError(new HttpErrorResponse({ status: 500 }))).toBe("The sign-off failed (HTTP 500).");
  });

  it("downloads the canonical JSON as access-review-minutes-<quarter>.json", () => {
    const { page } = setup({}, { template: "" });
    expect(page.downloadFile()).toBeNull();
    page.ngOnInit();

    const file = page.downloadFile()!;
    expect(file.fileName).toBe("access-review-minutes-2026-Q4.json");
    expect(file.content).toBe(canonicalJson);

    const anchor = document.createElement("a");
    const click = spyOn(anchor, "click");
    spyOn(document, "createElement").and.returnValue(anchor);
    const createObjectURL = spyOn(URL, "createObjectURL").and.returnValue("blob:minutes");
    spyOn(URL, "revokeObjectURL");
    page.download();
    expect(anchor.download).toBe("access-review-minutes-2026-Q4.json");
    expect(click).toHaveBeenCalledTimes(1);
    expect((createObjectURL.calls.mostRecent().args[0] as Blob).size).toBe(new Blob([canonicalJson]).size);
  });

  it("shows the no-access state for 403 on load", () => {
    const { page } = setup({ getAccessReviewMinutes: () => throwError(() => new HttpErrorResponse({ status: 403 })) }, { template: "" });
    page.ngOnInit();
    expect(page.forbidden).toBeTrue();
    expect(page.minutes).toBeNull();
  });
});
