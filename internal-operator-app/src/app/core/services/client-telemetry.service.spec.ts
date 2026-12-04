import { TestBed } from "@angular/core/testing";
import { HisHopeErrorReportingService, HisHopePerformanceTelemetryService } from "@his-hope/frontend-foundation";
import {
  CLIENT_TELEMETRY_ENDPOINT,
  CLIENT_TELEMETRY_OPTIONS,
  ClientTelemetryService,
  scrubRoute,
  scrubText,
} from "./client-telemetry.service";

describe("ClientTelemetryService", () => {
  let fetchSpy: jasmine.Spy;

  function setup(options: object = {}) {
    TestBed.configureTestingModule({
      providers: [{ provide: CLIENT_TELEMETRY_OPTIONS, useValue: { vitalsSampleRate: 1, warningSampleRate: 1, flushIntervalMs: 60_000, ...options } }],
    });
    const service = TestBed.inject(ClientTelemetryService);
    service.start();
    return {
      service,
      errors: TestBed.inject(HisHopeErrorReportingService),
      performance: TestBed.inject(HisHopePerformanceTelemetryService),
    };
  }

  function sentBodies(): { app: string; errors: { message: string; severity: string; statusCode?: number; route: string }[]; vitals: { name: string; value: number }[] }[] {
    return fetchSpy.calls.all().map((call) => JSON.parse(call.args[1].body));
  }

  beforeEach(() => {
    fetchSpy = spyOn(window, "fetch").and.resolveTo(new Response(null, { status: 202 }));
  });

  it("sends batched, scrubbed errors to the IdentityService sink", () => {
    const { service, errors } = setup();
    errors.report({ message: "Load failed for ops@nacoms.com.vn at /api/v1/lots?q=secret", severity: "error", statusCode: 500, url: "/api/v1/lots?q=secret" });
    errors.report({ message: "Second", severity: "warning", statusCode: 404 });
    expect(fetchSpy).not.toHaveBeenCalled();

    service.flush(false);

    expect(fetchSpy).toHaveBeenCalledTimes(1);
    const [url, init] = fetchSpy.calls.mostRecent().args;
    expect(url).toBe(CLIENT_TELEMETRY_ENDPOINT);
    expect(init.method).toBe("POST");
    expect(init.keepalive).toBeTrue();
    expect(init.headers["Authorization"]).toBeUndefined();
    const [body] = sentBodies();
    expect(body.app).toBe("internal-operator-app");
    expect(body.errors.length).toBe(2);
    expect(body.errors[0].message).toBe("Load failed for [email] at /api/v1/lots");
    expect(JSON.stringify(body)).not.toContain("secret");
    expect(body.errors[0].route).not.toContain("?");
  });

  it("sends a fatal error at once and skips duplicates and expected statuses", () => {
    const { errors } = setup();
    errors.report({ message: "Session expired", severity: "warning", statusCode: 401 });
    errors.report({ message: "Signature needed", severity: "warning", statusCode: 428 });
    errors.report({ message: "boom", severity: "fatal" });
    errors.report({ message: "boom", severity: "fatal" });

    expect(fetchSpy).toHaveBeenCalledTimes(1);
    expect(sentBodies()[0].errors.map((error) => error.message)).toEqual(["boom"]);
  });

  it("samples warnings", () => {
    const { service, errors } = setup({ warningSampleRate: 0 });
    errors.report({ message: "Not found", severity: "warning", statusCode: 404 });
    service.flush(false);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it("sends only the latest web vitals, and only when the page is hidden", () => {
    const { service, performance } = setup();
    performance.record("LCP", 1234.6);
    performance.record("CLS", 0.05);
    performance.record("CLS", 0.12345);
    performance.record("custom-metric", 10);

    service.flush(false);
    expect(fetchSpy).not.toHaveBeenCalled();

    service.flush(true);
    expect(sentBodies()[0].vitals).toEqual([
      jasmine.objectContaining({ name: "LCP", value: 1235 }),
      jasmine.objectContaining({ name: "CLS", value: 0.1235 }),
    ]);
  });

  it("swallows a failing endpoint without reporting it again", async () => {
    fetchSpy.and.rejectWith(new TypeError("Failed to fetch"));
    const { service, errors } = setup();
    errors.report({ message: "boom", severity: "error", statusCode: 500 });
    expect(() => service.flush(false)).not.toThrow();
    await Promise.resolve();
    errors.report({ message: "x", severity: "error", url: CLIENT_TELEMETRY_ENDPOINT });
    service.flush(false);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
  });

  it("does nothing when disabled", () => {
    const { service, errors } = setup({ enabled: false });
    errors.report({ message: "boom", severity: "fatal" });
    service.flush(true);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it("scrubs tokens, query strings and ids", () => {
    expect(scrubText("Bearer abc.def.ghi failed")).toBe("Bearer [token] failed");
    expect(scrubText("token eyJhbGciOi.eyJzdWIiOiIx.c2lnbmF0dXJl")).toBe("token [token]");
    expect(scrubText("https://operator.nacoms.com.vn/lots?id=1#x")).toBe("https://operator.nacoms.com.vn/lots");
    expect(scrubRoute("/lots/3f2504e0-4f89-11d3-9a0c-0305e82c3301/genealogy?x=1")).toBe("/lots/:id/genealogy");
    expect(scrubRoute("/orders/123456")).toBe("/orders/:id");
  });
});
