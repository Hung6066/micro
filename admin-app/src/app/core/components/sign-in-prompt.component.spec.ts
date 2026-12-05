import { provideZonelessChangeDetection } from "@angular/core";
import { ComponentFixture, TestBed, discardPeriodicTasks, fakeAsync, flush, tick } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable, of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { AccountDevicesApiService, SignInPrompt } from "../services/account-devices-api.service";
import { SIGN_IN_PROMPT_POLL_MS, SignInPromptComponent, signInPromptPollDelay } from "./sign-in-prompt.component";

const i18nMock = {
  t: (_key: string, fallback?: string, params?: Record<string, string | number>) =>
    Object.entries(params ?? {}).reduce(
      (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
      fallback ?? _key,
    ),
  locale: () => "en",
  formatDate: (value: string) => `date:${value}`,
};

function prompt(overrides: Partial<SignInPrompt> = {}): SignInPrompt {
  return {
    id: "p1",
    createdAt: new Date(Date.now() - 5_000).toISOString(),
    expiresAt: new Date(Date.now() + 120_000).toISOString(),
    browser: "Firefox 133",
    os: "macOS",
    deviceName: "MacBook",
    approximateLocation: "TP. Hồ Chí Minh, VN",
    lastIpMasked: "198.51.100.x",
    choices: [17, 42, 85],
    ...overrides,
  };
}

interface Setup {
  fixture: ComponentFixture<SignInPromptComponent>;
  component: SignInPromptComponent;
  api: {
    getSignInPrompts: jasmine.Spy<() => Observable<SignInPrompt[]>>;
    approveSignInPrompt: jasmine.Spy;
    denySignInPrompt: jasmine.Spy;
  };
  toast: { success: jasmine.Spy; info: jasmine.Spy };
}

function setup(prompts: () => Observable<SignInPrompt[]> = () => of([])): Setup {
  const api = {
    getSignInPrompts: jasmine.createSpy("getSignInPrompts").and.callFake(prompts),
    approveSignInPrompt: jasmine.createSpy("approveSignInPrompt").and.returnValue(of({ approved: true })),
    denySignInPrompt: jasmine.createSpy("denySignInPrompt").and.returnValue(of(undefined)),
  };
  const toast = { success: jasmine.createSpy("success"), info: jasmine.createSpy("info") };
  TestBed.configureTestingModule({
    imports: [SignInPromptComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: AccountDevicesApiService, useValue: api },
      { provide: HisHopeToastService, useValue: toast },
      { provide: HisHopeI18nService, useValue: i18nMock },
    ],
  });
  const fixture = TestBed.createComponent(SignInPromptComponent);
  return { fixture, component: fixture.componentInstance, api, toast };
}

describe("SignInPromptComponent", () => {
  let visibility: DocumentVisibilityState;

  beforeEach(() => {
    visibility = "visible";
    spyOnProperty(document, "visibilityState", "get").and.callFake(() => visibility);
  });

  function setVisibility(state: DocumentVisibilityState): void {
    visibility = state;
    document.dispatchEvent(new Event("visibilitychange"));
  }

  it("backs off 5 s, 10 s, 20 s ... up to 60 s", () => {
    expect(signInPromptPollDelay(0)).toBe(5_000);
    expect(signInPromptPollDelay(1)).toBe(10_000);
    expect(signInPromptPollDelay(2)).toBe(20_000);
    expect(signInPromptPollDelay(3)).toBe(40_000);
    expect(signInPromptPollDelay(4)).toBe(60_000);
    expect(signInPromptPollDelay(10)).toBe(60_000);
  });

  it("polls on start and then every 5 seconds", fakeAsync(() => {
    const { fixture, api } = setup();
    fixture.detectChanges();
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);

    tick(SIGN_IN_PROMPT_POLL_MS - 1);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);
    tick(1);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(2);
    tick(SIGN_IN_PROMPT_POLL_MS);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(3);
    fixture.destroy();
  }));

  it("pauses while the tab is hidden and polls again as soon as it is visible", fakeAsync(() => {
    const { fixture, api } = setup();
    fixture.detectChanges();
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);

    setVisibility("hidden");
    tick(SIGN_IN_PROMPT_POLL_MS * 6);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);

    setVisibility("visible");
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(2);
    tick(SIGN_IN_PROMPT_POLL_MS);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(3);
    fixture.destroy();
  }));

  it("does not poll when started in a hidden tab", fakeAsync(() => {
    visibility = "hidden";
    const { fixture, api } = setup();
    fixture.detectChanges();
    tick(SIGN_IN_PROMPT_POLL_MS * 3);
    expect(api.getSignInPrompts).not.toHaveBeenCalled();
    fixture.destroy();
  }));

  it("backs off after errors and resets after a success", fakeAsync(() => {
    let fail = true;
    const { fixture, api, component } = setup(() =>
      fail ? throwError(() => new HttpErrorResponse({ status: 503 })) : of([]),
    );
    fixture.detectChanges();
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);
    expect(component.consecutiveErrors).toBe(1);

    tick(9_999);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);
    tick(1);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(2);
    expect(component.consecutiveErrors).toBe(2);

    fail = false;
    tick(20_000);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(3);
    expect(component.consecutiveErrors).toBe(0);
    tick(SIGN_IN_PROMPT_POLL_MS);
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(4);
    fixture.destroy();
  }));

  it("stops polling when destroyed (signed out)", fakeAsync(() => {
    const { fixture, api } = setup();
    fixture.detectChanges();
    fixture.destroy();
    tick(SIGN_IN_PROMPT_POLL_MS * 4);
    setVisibility("visible");
    expect(api.getSignInPrompts).toHaveBeenCalledTimes(1);
  }));

  it("shows the prompt with device details, countdown and the three numbers", fakeAsync(() => {
    const { fixture } = setup(() => of([prompt()]));
    fixture.detectChanges();
    tick();
    fixture.detectChanges();

    const dialog: HTMLElement = fixture.nativeElement.querySelector("[role=alertdialog]");
    expect(dialog).not.toBeNull();
    expect(dialog.getAttribute("aria-modal")).toBe("true");
    const text = dialog.textContent ?? "";
    expect(text).toContain("Is this you signing in?");
    expect(text).toContain("MacBook — Firefox 133 · macOS");
    expect(text).toContain("TP. Hồ Chí Minh, VN");
    expect(text).toContain("198.51.100.x");
    expect(text).toContain("Pick the number shown on the sign-in screen");
    expect(text).toMatch(/0[12]:\d\d/);
    const choices = Array.from(dialog.querySelectorAll<HTMLButtonElement>(".sign-in-prompt__choice")).map((button) =>
      button.textContent?.trim(),
    );
    expect(choices).toEqual(["17", "42", "85"]);
    expect(document.activeElement?.textContent?.trim()).toBe("17");
    fixture.destroy();
    flush();
  }));

  it("approves with the picked number and closes the prompt", fakeAsync(() => {
    const { fixture, component, api, toast } = setup(() => of([prompt()]));
    fixture.detectChanges();
    tick();
    fixture.detectChanges();

    const buttons = fixture.nativeElement.querySelectorAll(".sign-in-prompt__choice") as NodeListOf<HTMLButtonElement>;
    buttons[1].click();
    fixture.detectChanges();

    expect(api.approveSignInPrompt).toHaveBeenCalledOnceWith("p1", 42);
    expect(component.active()).toBeNull();
    expect(toast.success).toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector("[role=alertdialog]")).toBeNull();

    // The server may still list it on the next poll; it stays answered.
    tick(SIGN_IN_PROMPT_POLL_MS);
    expect(component.active()).toBeNull();
    fixture.destroy();
    flush();
  }));

  it("shows that the number did not match on 409 sign_in_prompt_mismatch", fakeAsync(() => {
    const { fixture, component, api } = setup(() => of([prompt()]));
    api.approveSignInPrompt.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "sign_in_prompt_mismatch" } })),
    );
    fixture.detectChanges();
    tick();

    component.approve(component.active()!, 17);
    fixture.detectChanges();

    expect(component.outcome()).toBe("mismatch");
    expect(component.active()).toBeNull();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain("The number did not match");
    expect(text).toContain("that sign-in was blocked");

    component.closeOutcome();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector("[role=alertdialog]")).toBeNull();
    fixture.destroy();
    flush();
  }));

  it("keeps the prompt open with an error when approving fails for another reason", fakeAsync(() => {
    const { fixture, component, api } = setup(() => of([prompt()]));
    api.approveSignInPrompt.and.returnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    fixture.detectChanges();
    tick();

    component.approve(component.active()!, 42);
    expect(component.active()?.id).toBe("p1");
    expect(component.errorMessage()).toBe("Your answer could not be sent (HTTP 500). Try again.");
    expect(component.busy()).toBeFalse();
    fixture.destroy();
    flush();
  }));

  it("denies with 'No, it's not me' and reports the sign-in as blocked", fakeAsync(() => {
    const { fixture, component, api } = setup(() => of([prompt()]));
    fixture.detectChanges();
    tick();
    fixture.detectChanges();

    const deny = fixture.nativeElement.querySelector(".hh-button--danger") as HTMLButtonElement;
    expect(deny.textContent?.trim()).toBe("No, it's not me");
    deny.click();
    fixture.detectChanges();

    expect(api.denySignInPrompt).toHaveBeenCalledOnceWith("p1");
    expect(component.active()).toBeNull();
    expect(component.outcome()).toBe("denied");
    expect(fixture.nativeElement.textContent).toContain("Sign-in blocked");
    fixture.destroy();
    flush();
  }));

  it("drops prompts when they expire and ignores ones that are already expired", fakeAsync(() => {
    const soon = prompt({ id: "soon", expiresAt: new Date(Date.now() + 3_000).toISOString() });
    const stale = prompt({ id: "stale", expiresAt: new Date(Date.now() - 1_000).toISOString() });
    let served = [soon, stale];
    const { fixture, component } = setup(() => of(served));
    fixture.detectChanges();
    tick();

    expect(component.prompts().map((item) => item.id)).toEqual(["soon"]);
    expect(component.countdown()).toBe("00:03");

    served = [];
    tick(1_000);
    expect(component.countdown()).toBe("00:02");
    tick(2_000);
    expect(component.active()).toBeNull();
    fixture.destroy();
    flush();
    discardPeriodicTasks();
  }));

  it("shows the oldest prompt first and moves to the next after answering", fakeAsync(() => {
    const older = prompt({ id: "older", createdAt: new Date(Date.now() - 30_000).toISOString() });
    const newer = prompt({ id: "newer", createdAt: new Date(Date.now() - 1_000).toISOString() });
    const { fixture, component } = setup(() => of([newer, older]));
    fixture.detectChanges();
    tick();

    expect(component.active()?.id).toBe("older");
    component.approve(component.active()!, 42);
    expect(component.active()?.id).toBe("newer");
    fixture.destroy();
    flush();
  }));
});
