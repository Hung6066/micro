import { TestBed } from "@angular/core/testing";
import { HttpClient, HttpErrorResponse, HttpHeaders, provideHttpClient, withInterceptors } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { rowVersionInterceptor } from "./row-version.interceptor";
import { ifMatch, ifMatchHeaderValue, isConcurrencyConflict, rowVersionOf } from "../http/row-version";

describe("rowVersionInterceptor (plan 2.6 If-Match)", () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  const url = "/api/v1/manufacturing/deviations/d1/approve";
  const conflictBody = { title: "The record was changed by someone else.", status: 409, errorCode: "concurrency_conflict", rowVersion: "8812" };

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([rowVersionInterceptor])), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  it("sends the loaded record's rowVersion as a quoted If-Match on a write", () => {
    http.post(url, { actor: "qa" }, { context: ifMatch({ id: "d1", rowVersion: "8811" }) }).subscribe();
    const request = backend.expectOne(url);
    expect(request.request.headers.get("If-Match")).toBe('"8811"');
    request.flush({});
  });

  it("works for PATCH and accepts a bare version string or a numeric version", () => {
    http.patch("/api/v1/manufacturing/suppliers/s1", {}, { context: ifMatch("42") }).subscribe();
    expect(backend.expectOne("/api/v1/manufacturing/suppliers/s1").request.headers.get("If-Match")).toBe('"42"');
    http.post(url, {}, { context: ifMatch({ rowVersion: 7 }) }).subscribe();
    expect(backend.expectOne(url).request.headers.get("If-Match")).toBe('"7"');
  });

  it("leaves the request alone when the version is unknown (older API, record without rowVersion)", () => {
    http.post(url, {}, { context: ifMatch({ id: "d1" }) }).subscribe();
    http.post(url, {}, { context: ifMatch(null) }).subscribe();
    http.post(url, {}, { context: ifMatch({ rowVersion: "  " }) }).subscribe();
    http.post(url, {}).subscribe();
    const requests = backend.match(url);
    expect(requests.length).toBe(4);
    for (const request of requests) {
      expect(request.request.headers.has("If-Match")).toBeFalse();
      request.flush({});
    }
  });

  it("never adds If-Match to a read and never replaces one the caller set", () => {
    http.get("/api/v1/manufacturing/deviations", { context: ifMatch("5") }).subscribe();
    expect(backend.expectOne("/api/v1/manufacturing/deviations").request.headers.has("If-Match")).toBeFalse();

    http.post(url, {}, { context: ifMatch("5"), headers: new HttpHeaders({ "If-Match": "*" }) }).subscribe();
    expect(backend.expectOne(url).request.headers.get("If-Match")).toBe("*");
  });

  it("passes a 409 concurrency_conflict through once: no retry with the newer version, nothing overwritten", () => {
    let failure: HttpErrorResponse | undefined;
    http.post(url, {}, { context: ifMatch("8811") }).subscribe({ error: (error: HttpErrorResponse) => (failure = error) });
    backend.expectOne(url).flush(conflictBody, { status: 409, statusText: "Conflict", headers: { ETag: '"8812"' } });

    backend.expectNone(url);
    expect(failure?.status).toBe(409);
    expect(isConcurrencyConflict(failure)).toBeTrue();
  });

  it("tells a concurrency conflict apart from other errors", () => {
    expect(isConcurrencyConflict(new HttpErrorResponse({ status: 409, error: { errorCode: "concurrency_conflict" } }))).toBeTrue();
    expect(isConcurrencyConflict(new HttpErrorResponse({ status: 409, error: { errorCode: "invalid_transition" } }))).toBeFalse();
    expect(isConcurrencyConflict(new HttpErrorResponse({ status: 412, error: { errorCode: "concurrency_conflict" } }))).toBeFalse();
    expect(isConcurrencyConflict(new HttpErrorResponse({ status: 409, error: "Conflict" }))).toBeFalse();
    expect(isConcurrencyConflict(new Error("concurrency_conflict"))).toBeFalse();
  });

  it("normalizes versions and entity tags", () => {
    expect(rowVersionOf({ rowVersion: " 12 " })).toBe("12");
    expect(rowVersionOf(undefined)).toBeNull();
    expect(ifMatchHeaderValue('W/"12"')).toBe('"12"');
    expect(ifMatchHeaderValue('"12"')).toBe('"12"');
  });
});
