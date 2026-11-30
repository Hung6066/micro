import { TestBed } from "@angular/core/testing";
import { DOCUMENT } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable, Subject, of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { MobileSignInPromptComponent } from "./mobile-sign-in-prompt.component";
import {
  MobileSignInPrompt,
  MobileSignInPromptsApiService,
} from "../core/services/sign-in-prompts-api.service";
import { SIGN_IN_PROMPT_POLL_MS } from "../core/sign-in-prompt.util";

const NOW = Date.parse("2026-11-30T10:00:00Z");

function prompt(id: string, secondsLeft = 90, ageSeconds = 10): MobileSignInPrompt {
  return {
    id,
    createdAt: new Date(NOW - ageSeconds * 1000).toISOString(),
    expiresAt: new Date(NOW + secondsLeft * 1000).toISOString(),
    browser: "Chrome 131",
    os: "Windows 11",
    deviceName: "Work laptop",
    approximateLocation: "Hà Nội, VN",
    lastIpMasked: "203.0.113.x",
    choices: [12, 47, 85],
  };
}

interface FakeDocument {
  visibilityState: DocumentVisibilityState;
  listeners: (() => void)[];
  addEventListener: (type: string, listener: () => void) => void;
  removeEventListener: jasmine.Spy;
}

describe("MobileSignInPromptComponent", () => {
  let api: { getPrompts: jasmine.Spy; approve: jasmine.Spy; deny: jasmine.Spy };
  let fakeDocument: FakeDocument;

  beforeEach(() => {
    jasmine.clock().install();
    jasmine.clock().mockDate(new Date(NOW));
    api = {
      getPrompts: jasmine.createSpy("getPrompts").and.returnValue(of([prompt("p1")])),
      approve: jasmine.createSpy("approve").and.returnValue(of({ approved: true })),
      deny: jasmine.createSpy("deny").and.returnValue(of(undefined)),
    };
    fakeDocument = {
      visibilityState: "visible",
      listeners: [],
      addEventListener(type, listener) {
        if (type === "visibilitychange") this.listeners.push(listener);
      },
      removeEventListener: jasmine.createSpy("removeEventListener"),
    };
  });

  afterEach(() => jasmine.clock().uninstall());

  function create(): MobileSignInPromptComponent {
    TestBed.configureTestingModule({
      providers: [
        { provide: MobileSignInPromptsApiService, useValue: api },
        { provide: DOCUMENT, useValue: fakeDocument },
        {
          provide: HisHopeI18nService,
          useValue: {
            t: (_key: string, fallback: string, params: Record<string, unknown> = {}) =>
              Object.entries(params).reduce(
                (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
                fallback,
              ),
            formatDateTime: (value: string) => value,
          },
        },
      ],
    });
    const component = TestBed.runInInjectionContext(() => new MobileSignInPromptComponent());
    component.ngOnInit();
    return component;
  }

  function setHidden(hidden: boolean): void {
    fakeDocument.visibilityState = hidden ? "hidden" : "visible";
    fakeDocument.listeners.forEach((listener) => listener());
  }

  it("shows the oldest open prompt with its countdown", () => {
    api.getPrompts.and.returnValue(of([prompt("newer", 90, 5), prompt("older", 30, 20)]));
    const component = create();

    expect(component.active()?.id).toBe("older");
    expect(component.countdown()).toBe("0:30");
    expect(component.deviceText(component.active()!)).toBe("Work laptop — Chrome 131 · Windows 11");
    jasmine.clock().tick(1000);
    expect(component.countdown()).toBe("0:29");
    component.stop();
  });

  it("polls every 5 s while visible and stops while hidden or after leaving", () => {
    const component = create();
    expect(api.getPrompts).toHaveBeenCalledTimes(1);

    jasmine.clock().tick(SIGN_IN_PROMPT_POLL_MS);
    expect(api.getPrompts).toHaveBeenCalledTimes(2);

    setHidden(true);
    jasmine.clock().tick(SIGN_IN_PROMPT_POLL_MS * 3);
    expect(api.getPrompts).toHaveBeenCalledTimes(2);

    setHidden(false);
    expect(api.getPrompts).toHaveBeenCalledTimes(3);

    component.stop();
    jasmine.clock().tick(SIGN_IN_PROMPT_POLL_MS * 3);
    expect(api.getPrompts).toHaveBeenCalledTimes(3);
    expect(fakeDocument.removeEventListener).toHaveBeenCalled();
  });

  it("approves with the picked number", () => {
    const component = create();
    component.approve(component.active()!, 47);

    expect(api.approve).toHaveBeenCalledOnceWith("p1", 47);
    expect(component.outcome()).toBe("approved");
    expect(component.active()).toBeNull();
    component.stop();
  });

  it("does not show an answered prompt again when a poll still returns it", () => {
    const component = create();
    component.approve(component.active()!, 47);
    component.closeOutcome();

    jasmine.clock().tick(SIGN_IN_PROMPT_POLL_MS);
    expect(api.getPrompts).toHaveBeenCalledTimes(2);
    expect(component.active()).toBeNull();
    component.stop();
  });

  it("reports a blocked sign-in when the number did not match", () => {
    api.approve.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "sign_in_prompt_mismatch" } })),
    );
    const component = create();
    component.approve(component.active()!, 12);

    expect(component.outcome()).toBe("mismatch");
    expect(component.active()).toBeNull();
    expect(component.busy()).toBeFalse();
    component.stop();
  });

  it("reports an expired request when the prompt was already answered", () => {
    api.approve.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "sign_in_prompt_closed" } })),
    );
    const component = create();
    component.approve(component.active()!, 47);

    expect(component.outcome()).toBe("expired");
    component.stop();
  });

  it("explains that only a trusted device can answer", () => {
    api.approve.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 403, error: { errorCode: "trusted_device_required" } })),
    );
    const component = create();
    component.approve(component.active()!, 47);

    expect(component.outcome()).toBe("untrusted");
    component.stop();
  });

  it("keeps the prompt and shows a retryable error on other failures", () => {
    api.approve.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const component = create();
    component.approve(component.active()!, 47);

    expect(component.outcome()).toBeNull();
    expect(component.active()?.id).toBe("p1");
    expect(component.errorMessage()).toBe("Your answer could not be sent (HTTP 503). Try again.");
    expect(component.busy()).toBeFalse();
    component.stop();
  });

  it("ignores a second tap while an answer is being sent", () => {
    const pending = new Subject<{ approved: boolean }>();
    api.approve.and.returnValue(pending as Observable<{ approved: boolean }>);
    const component = create();
    component.approve(component.active()!, 47);
    component.approve(component.active()!, 12);
    component.deny(component.active()!);

    expect(api.approve).toHaveBeenCalledTimes(1);
    expect(api.deny).not.toHaveBeenCalled();
    pending.next({ approved: true });
    expect(component.outcome()).toBe("approved");
    component.stop();
  });

  it("blocks the sign-in when denied", () => {
    const component = create();
    component.deny(component.active()!);

    expect(api.deny).toHaveBeenCalledOnceWith("p1");
    expect(component.outcome()).toBe("denied");
    component.stop();
  });

  it("treats a deny on a gone prompt as expired", () => {
    api.deny.and.returnValue(throwError(() => new HttpErrorResponse({ status: 410 })));
    const component = create();
    component.deny(component.active()!);

    expect(component.outcome()).toBe("expired");
    component.stop();
  });

  it("shows the expired outcome when the shown prompt runs out", () => {
    api.getPrompts.and.returnValue(of([prompt("p1", 2)]));
    const component = create();
    api.getPrompts.and.returnValue(of([]));

    jasmine.clock().tick(2000);
    expect(component.active()).toBeNull();
    expect(component.outcome()).toBe("expired");
    component.stop();
  });

  it("shows the load error only before the first successful load", () => {
    api.getPrompts.and.returnValue(throwError(() => new HttpErrorResponse({ status: 502 })));
    const component = create();

    expect(component.loadError()).toBe("Unable to check for sign-in requests (HTTP 502).");
    api.getPrompts.and.returnValue(of([]));
    jasmine.clock().tick(SIGN_IN_PROMPT_POLL_MS);
    expect(component.loadError()).toBe("");
    expect(component.loaded()).toBeTrue();
    component.stop();
  });
});
