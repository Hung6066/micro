import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { TestBed } from "@angular/core/testing";
import { environment } from "../../../environments/environment";
import {
  AccessReviewInventory,
  ZeroTrustApiService,
  ZeroTrustScorecard,
  isStepUpError,
  zeroTrustErrorCode,
} from "./zero-trust-api.service";

describe("ZeroTrustApiService", () => {
  let service: ZeroTrustApiService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), ZeroTrustApiService],
    });
    service = TestBed.inject(ZeroTrustApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it("reads the scorecard from the IAM zero-trust endpoint", () => {
    const body: ZeroTrustScorecard = { generatedAt: "2026-11-29T08:00:00Z", overall: "green", metrics: [] };
    let result: ZeroTrustScorecard | undefined;
    service.getScorecard().subscribe((value) => (result = value));

    const request = http.expectOne(`${environment.adminApiUrl}/iam/zero-trust/scorecard`);
    expect(request.request.method).toBe("GET");
    request.flush(body);
    expect(result).toEqual(body);
  });

  it("reads the access review inventory from the IAM zero-trust endpoint", () => {
    const body: AccessReviewInventory = {
      generatedAt: "2026-11-29T08:00:00Z",
      quarter: "2026-Q4",
      privilegedAccounts: [],
      agentRootDevices: [],
      workloadRoles: [],
      liveAgentRootGrants: [],
      liveBreakGlass: [],
    };
    let result: AccessReviewInventory | undefined;
    service.getAccessReviewInventory().subscribe((value) => (result = value));

    const request = http.expectOne(`${environment.adminApiUrl}/iam/zero-trust/access-review-inventory`);
    expect(request.request.method).toBe("GET");
    request.flush(body);
    expect(result).toEqual(body);
  });

  it("lists operator devices and posts disable / enable without a body", () => {
    service.getDevices().subscribe();
    const list = http.expectOne(`${environment.adminApiUrl}/iam/zero-trust/devices`);
    expect(list.request.method).toBe("GET");
    list.flush({ mode: "Report", maxReportAgeMinutes: 1440, items: [] });

    service.disableDevice("d/1").subscribe();
    const disable = http.expectOne(`${environment.adminApiUrl}/iam/zero-trust/devices/d%2F1/disable`);
    expect(disable.request.method).toBe("POST");
    expect(disable.request.body).toBeNull();
    disable.flush({});

    service.enableDevice("d1").subscribe();
    const enable = http.expectOne(`${environment.adminApiUrl}/iam/zero-trust/devices/d1/enable`);
    expect(enable.request.method).toBe("POST");
    enable.flush({});
  });

  it("reads the minutes for the current or a given quarter and signs a digest", () => {
    const url = `${environment.adminApiUrl}/iam/zero-trust/access-review-minutes`;
    service.getAccessReviewMinutes().subscribe();
    const current = http.expectOne((request) => request.url === url);
    expect(current.request.params.has("quarter")).toBeFalse();
    current.flush({});

    service.getAccessReviewMinutes("2026-Q3").subscribe();
    const given = http.expectOne((request) => request.url === url);
    expect(given.request.params.get("quarter")).toBe("2026-Q3");
    given.flush({});

    service.signOffAccessReviewMinutes("2026-Q4", "ab".repeat(32)).subscribe();
    const signOff = http.expectOne(`${url}/sign-off`);
    expect(signOff.request.method).toBe("POST");
    expect(signOff.request.body).toEqual({ quarter: "2026-Q4", digest: "ab".repeat(32) });
    signOff.flush({});
  });

  it("recognises the step-up error codes", () => {
    expect(isStepUpError(zeroTrustErrorCode({ error: { errorCode: "step_up_required" } }))).toBeTrue();
    expect(isStepUpError(zeroTrustErrorCode({ error: { errorCode: "passkey_step_up_required" } }))).toBeTrue();
    expect(isStepUpError(zeroTrustErrorCode({ error: { errorCode: "minutes_changed" } }))).toBeFalse();
    expect(zeroTrustErrorCode({ error: null })).toBeUndefined();
  });
});
