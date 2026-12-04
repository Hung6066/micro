import { TestBed, fakeAsync, flushMicrotasks } from "@angular/core/testing";
import { HttpClient, HttpErrorResponse, provideHttpClient, withInterceptors } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import {
  SIGNATURE_REASON_HEADER,
  SIGNATURE_SIGN_IN_NAVIGATOR,
  electronicSignatureInterceptor,
} from "./electronic-signature.interceptor";
import { OperatorConfirmRequest, OperatorConfirmResult, OperatorConfirmService } from "../services/operator-confirm.service";

describe("electronicSignatureInterceptor", () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let ask: jasmine.Spy<(request: OperatorConfirmRequest) => Promise<OperatorConfirmResult>>;
  let navigate: jasmine.Spy<(url: string) => void>;

  const reasonRequired = { errorCode: "signature_reason_required", signatureMeaning: "Phê duyệt" };
  const reauthRequired = { errorCode: "signature_reauthentication_required", maxAuthAgeMinutes: 5 };

  beforeEach(() => {
    ask = jasmine.createSpy("ask");
    navigate = jasmine.createSpy("navigate");
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([electronicSignatureInterceptor])),
        provideHttpClientTesting(),
        { provide: OperatorConfirmService, useValue: { ask } },
        { provide: SIGNATURE_SIGN_IN_NAVIGATOR, useValue: navigate },
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  function post() {
    const outcome: { value?: unknown; error?: HttpErrorResponse } = {};
    http.post("/api/v1/manufacturing/lots/1/release", { disposition: "Released" }).subscribe({
      next: (value) => (outcome.value = value),
      error: (error: HttpErrorResponse) => (outcome.error = error),
    });
    return outcome;
  }

  function reject428(body: object) {
    backend.expectOne((req) => req.url.endsWith("/release") && !req.headers.has(SIGNATURE_REASON_HEADER))
      .flush(body, { status: 428, statusText: "Precondition Required" });
  }

  it("asks for a reason and retries with the percent-encoded X-Signature-Reason header", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: true, reason: "Lô đạt chuẩn; ký duyệt" });
    const outcome = post();

    reject428(reasonRequired);
    flushMicrotasks();

    expect(ask).toHaveBeenCalledTimes(1);
    const question = ask.calls.mostRecent().args[0];
    expect(question.reason).toBe("required");
    expect(question.title).toContain("Phê duyệt");

    const retry = backend.expectOne((req) => req.headers.has(SIGNATURE_REASON_HEADER));
    expect(retry.request.headers.get(SIGNATURE_REASON_HEADER)).toBe(encodeURIComponent("Lô đạt chuẩn; ký duyệt"));
    expect(retry.request.body).toEqual({ disposition: "Released" });
    retry.flush({ ok: true });

    expect(outcome.value).toEqual({ ok: true });
    expect(outcome.error).toBeUndefined();
    expect(navigate).not.toHaveBeenCalled();
  }));

  it("does not resend and returns the 428 when the user cancels the signature", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: false, reason: "" });
    const outcome = post();

    reject428(reasonRequired);
    flushMicrotasks();

    backend.expectNone((req) => req.headers.has(SIGNATURE_REASON_HEADER));
    expect(outcome.error?.status).toBe(428);
  }));

  it("sends the user through a pushed sign-in request when a fresh sign-in is required", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: true, reason: "" });
    const outcome = post();

    reject428(reauthRequired);
    flushMicrotasks();

    expect(ask.calls.mostRecent().args[0].message).toContain("5");
    expect(outcome.error?.status).toBe(428);

    const loginRequest = backend.expectOne("/api/v1/auth/login-requests");
    expect(loginRequest.request.method).toBe("POST");
    expect(loginRequest.request.withCredentials).toBeTrue();
    expect((loginRequest.request.body as { returnUrl: string }).returnUrl).toContain(`${window.location.origin}/auth/login?returnUrl=`);
    loginRequest.flush({ loginRequest: "abcdefghijklmnop_1234" });

    expect(navigate).toHaveBeenCalledOnceWith(`${window.location.origin}/Account/Login?prompt=login&login_request=abcdefghijklmnop_1234`);
  }));

  it("falls back to the plain sign-in URL when the login request cannot be created", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: true, reason: "" });
    post();
    reject428(reauthRequired);
    flushMicrotasks();

    backend.expectOne("/api/v1/auth/login-requests").flush("no", { status: 404, statusText: "Not Found" });

    const target = new URL(navigate.calls.mostRecent().args[0]);
    expect(target.pathname).toBe("/Account/Login");
    expect(target.searchParams.get("prompt")).toBe("login");
    expect(target.searchParams.get("spaOrigin")).toBe(window.location.origin);
    expect(target.searchParams.get("returnUrl")).toContain("/auth/login?returnUrl=");
  }));

  it("explains MFA and sends the user through a fresh sign-in when the signature needs MFA", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: true, reason: "" });
    const outcome = post();
    reject428({ errorCode: "signature_mfa_required", maxAuthAgeMinutes: 5 });
    flushMicrotasks();

    expect(ask).toHaveBeenCalledTimes(1);
    const question = ask.calls.mostRecent().args[0];
    expect(question.title).toContain("MFA");
    expect(question.message).toContain("MFA");
    expect(question.reason).toBeUndefined();
    expect(outcome.error?.status).toBe(428);
    backend.expectNone((req) => req.headers.has(SIGNATURE_REASON_HEADER));

    backend.expectOne("/api/v1/auth/login-requests").flush({ loginRequest: "abcdefghijklmnop_1234" });
    expect(navigate).toHaveBeenCalledOnceWith(`${window.location.origin}/Account/Login?prompt=login&login_request=abcdefghijklmnop_1234`);
  }));

  it("stays on the page when the user declines to sign in again", fakeAsync(() => {
    ask.and.resolveTo({ confirmed: false, reason: "" });
    const outcome = post();
    reject428(reauthRequired);
    flushMicrotasks();

    backend.expectNone("/api/v1/auth/login-requests");
    expect(navigate).not.toHaveBeenCalled();
    expect(outcome.error?.status).toBe(428);
  }));

  it("passes other errors through untouched", fakeAsync(() => {
    const outcome = post();
    backend.expectOne((req) => req.url.endsWith("/release")).flush({ errorCode: "x" }, { status: 400, statusText: "Bad Request" });
    flushMicrotasks();

    expect(ask).not.toHaveBeenCalled();
    expect(outcome.error?.status).toBe(400);
  }));
});
