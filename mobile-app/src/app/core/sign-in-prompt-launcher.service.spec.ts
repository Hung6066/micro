import { TestBed } from "@angular/core/testing";
import { Router } from "@angular/router";
import { OidcSecurityService } from "angular-auth-oidc-client";
import { BehaviorSubject, of, throwError } from "rxjs";
import { MobileSignInPromptLauncher } from "./sign-in-prompt-launcher.service";
import { MobileSignInPrompt, MobileSignInPromptsApiService } from "./services/sign-in-prompts-api.service";
import { SIGN_IN_PROMPT_ROUTE } from "./sign-in-prompt.util";

describe("MobileSignInPromptLauncher", () => {
  const open: MobileSignInPrompt = {
    id: "p1",
    createdAt: new Date(Date.now() - 10_000).toISOString(),
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    choices: [12, 47, 85],
  };
  let router: { url: string; navigateByUrl: jasmine.Spy };
  let api: { getPrompts: jasmine.Spy };
  let authenticated: BehaviorSubject<{ isAuthenticated: boolean }>;
  let launcher: MobileSignInPromptLauncher;

  beforeEach(() => {
    router = { url: "/admin/dashboard", navigateByUrl: jasmine.createSpy("navigateByUrl").and.resolveTo(true) };
    api = { getPrompts: jasmine.createSpy("getPrompts").and.returnValue(of([open])) };
    authenticated = new BehaviorSubject<{ isAuthenticated: boolean }>({ isAuthenticated: true });
    TestBed.configureTestingModule({
      providers: [
        { provide: Router, useValue: router },
        { provide: MobileSignInPromptsApiService, useValue: api },
        { provide: OidcSecurityService, useValue: { isAuthenticated$: authenticated } },
      ],
    });
    launcher = TestBed.inject(MobileSignInPromptLauncher);
  });

  it("opens the screen when a prompt is waiting", async () => {
    expect(await launcher.checkAndOpen()).toBeTrue();
    expect(router.navigateByUrl).toHaveBeenCalledOnceWith(SIGN_IN_PROMPT_ROUTE);
  });

  it("stays put when nothing is waiting or every prompt has expired", async () => {
    api.getPrompts.and.returnValue(of([{ ...open, expiresAt: new Date(Date.now() - 1000).toISOString() }]));
    expect(await launcher.checkAndOpen()).toBeFalse();
    api.getPrompts.and.returnValue(of([]));
    expect(await launcher.checkAndOpen()).toBeFalse();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
  });

  it("does not call the API while signed out", async () => {
    authenticated.next({ isAuthenticated: false });
    expect(await launcher.checkAndOpen()).toBeFalse();
    expect(api.getPrompts).not.toHaveBeenCalled();
  });

  it("swallows API failures", async () => {
    api.getPrompts.and.returnValue(throwError(() => new Error("offline")));
    expect(await launcher.checkAndOpen()).toBeFalse();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
  });

  it("does nothing when the screen is already open", async () => {
    router.url = `${SIGN_IN_PROMPT_ROUTE}?from=push`;
    expect(await launcher.checkAndOpen()).toBeFalse();
    expect(api.getPrompts).not.toHaveBeenCalled();
  });

  it("shares one check between concurrent triggers", async () => {
    const [first, second] = await Promise.all([launcher.checkAndOpen(), launcher.checkAndOpen()]);
    expect(first).toBeTrue();
    expect(second).toBeTrue();
    expect(api.getPrompts).toHaveBeenCalledTimes(1);
  });

  it("routes a tapped sign-in push straight to the screen", () => {
    expect(launcher.handlePushTapped({ title: "Có phải bạn đang đăng nhập?", data: {} })).toBeTrue();
    expect(router.navigateByUrl).toHaveBeenCalledOnceWith(SIGN_IN_PROMPT_ROUTE);
    expect(api.getPrompts).not.toHaveBeenCalled();
  });

  it("checks for prompts when the sign-in push arrives in the foreground", async () => {
    expect(launcher.handlePushReceived({ title: "Có phải bạn đang đăng nhập?" })).toBeTrue();
    await launcher.checkAndOpen();
    expect(api.getPrompts).toHaveBeenCalledTimes(1);
    expect(router.navigateByUrl).toHaveBeenCalledOnceWith(SIGN_IN_PROMPT_ROUTE);
  });

  it("leaves other pushes to the default handling", () => {
    expect(launcher.handlePushTapped({ title: "Đăng nhập mới vào tài khoản" })).toBeFalse();
    expect(launcher.handlePushReceived({ title: "Đăng nhập mới vào tài khoản" })).toBeFalse();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
  });
});
