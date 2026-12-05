import { TestBed } from "@angular/core/testing";
import { HttpClient, HttpErrorResponse } from "@angular/common/http";
import { Router, UrlTree, provideRouter } from "@angular/router";
import { OidcSecurityService } from "angular-auth-oidc-client";
import { Observable, firstValueFrom, of, throwError } from "rxjs";
import { HisHopeAuthCoordinator } from "@his-hope/frontend-foundation/auth";
import { AuthService } from "../services/auth.service";
import { operatorPortalGuard } from "./operator-portal.guard";

describe("operatorPortalGuard", () => {
  let coordinator: HisHopeAuthCoordinator | undefined;

  afterEach(() => coordinator?.dispose());

  /** A real coordinator behind the AuthService seam, with a spied HttpClient. */
  function setUp(statusResponse: () => Observable<unknown>): jasmine.Spy {
    const get = jasmine.createSpy("get").and.callFake(() => statusResponse());
    const http = { get, post: jasmine.createSpy("post").and.returnValue(of(void 0)) } as unknown as HttpClient;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: AuthService,
          useValue: {
            getSessionStatus: (options?: { forceRefresh?: boolean }) => coordinator!.getSessionStatus(options),
          },
        },
      ],
    });
    coordinator = new HisHopeAuthCoordinator(
      { logoffLocal: jasmine.createSpy("logoffLocal") } as unknown as OidcSecurityService,
      http,
      TestBed.inject(Router),
      {
        defaultReturnUrl: "/dashboard",
        sessionStatusUrl: "/api/v1/auth/session-status",
        bffOnly: true,
        authChannelName: `operator_guard_spec_${Math.random()}`,
        sessionMonitorInitialDelayMs: 600_000,
        sessionMonitorIntervalMs: 600_000,
      },
    );
    return get;
  }

  function run(): Promise<boolean | UrlTree> {
    const result = TestBed.runInInjectionContext(() => operatorPortalGuard({} as never, {} as never));
    return firstValueFrom(result as Observable<boolean | UrlTree>);
  }

  function path(outcome: boolean | UrlTree): string | boolean {
    return outcome instanceof UrlTree ? TestBed.inject(Router).serializeUrl(outcome) : outcome;
  }

  it("reuses the coordinator's cached status instead of calling session-status per navigation", async () => {
    const get = setUp(() => of({ authenticated: true, portalClass: "operator" }));
    expect(get).toHaveBeenCalledTimes(1); // startup check

    expect(await run()).toBeTrue();
    expect(await run()).toBeTrue();
    expect(await run()).toBeTrue();
    expect(get).toHaveBeenCalledTimes(1);
  });

  it("sends customer and end-user portal sessions to sign in", async () => {
    for (const portalClass of ["customer_operator", "end_user"]) {
      TestBed.resetTestingModule();
      coordinator?.dispose();
      setUp(() => of({ authenticated: true, portalClass }));
      expect(path(await run())).toBe("/auth/login");
    }
  });

  it("fails closed when the session status cannot be read", async () => {
    setUp(() => throwError(() => new HttpErrorResponse({ status: 503 })));
    expect(path(await run())).toBe("/auth/login");
  });
});
