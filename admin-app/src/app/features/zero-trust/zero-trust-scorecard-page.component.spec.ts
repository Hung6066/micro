import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { ZeroTrustApiService, ZeroTrustScorecard } from "../../core/services/zero-trust-api.service";
import { ZeroTrustScorecardPageComponent } from "./zero-trust-scorecard-page.component";

const scorecard: ZeroTrustScorecard = {
  generatedAt: "2026-11-29T08:00:00Z",
  overall: "amber",
  metrics: [
    { key: "privileged_passkey_coverage", label: "Privileged passkey coverage", pillar: "identity", value: 87.456, unit: "%", target: 100, status: "amber", detail: "7 of 8 privileged accounts" },
    { key: "stale_agent_devices", label: "Stale agent devices", pillar: "devices", value: 2, unit: "count", target: 0, status: "red", detail: null },
    { key: "overdue_access_reviews", label: "Overdue access reviews", pillar: "governance", value: 0, unit: "count", target: 0, status: "green", detail: null },
    { key: "audit_chain_integrity", label: "Audit chain integrity", pillar: "observability", value: 1, unit: "bool", target: 1, status: "green", detail: "verified" },
    // Not known to this client yet: must still render with the API label.
    { key: "device_posture_compliance", label: "Device posture compliance", pillar: "devices", value: 50, unit: "%", target: 95, status: "red", detail: "new metric" },
  ],
};

const translations: Record<string, string> = {
  "admin.zeroTrustMetrics.privileged_passkey_coverage": "Passkey coverage (privileged)",
};

function setup(api: Partial<ZeroTrustApiService>, template?: string) {
  TestBed.configureTestingModule({
    imports: [ZeroTrustScorecardPageComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: ZeroTrustApiService, useValue: { getScorecard: () => of(scorecard), ...api } },
      {
        provide: HisHopeI18nService,
        useValue: {
          t: (key: string, fallback?: string, params?: Record<string, string | number>) =>
            Object.entries(params ?? {}).reduce(
              (value, [name, replacement]) => value.split(`{{${name}}}`).join(String(replacement)),
              translations[key] ?? fallback ?? key,
            ),
          locale: () => "en",
        },
      },
    ],
  });
  if (template !== undefined) TestBed.overrideComponent(ZeroTrustScorecardPageComponent, { set: { template } });
  return TestBed.createComponent(ZeroTrustScorecardPageComponent).componentInstance;
}

describe("ZeroTrustScorecardPageComponent", () => {
  it("groups every returned metric by pillar, including a metric key it does not know", () => {
    const getScorecard = jasmine.createSpy("getScorecard").and.returnValue(of(scorecard));
    const page = setup({ getScorecard }, "");
    page.ngOnInit();

    expect(getScorecard).toHaveBeenCalledTimes(1);
    expect(page.loading).toBeFalse();
    expect(page.groups.map((group) => group.pillar)).toEqual(["identity", "devices", "governance", "observability"]);
    const devices = page.groups.find((group) => group.pillar === "devices")!;
    expect(devices.metrics.map((metric) => metric.key)).toEqual(["stale_agent_devices", "device_posture_compliance"]);
    expect(page.metricLabel(scorecard.metrics[0])).toBe("Passkey coverage (privileged)");
    expect(page.metricLabel(scorecard.metrics[4])).toBe("Device posture compliance");
  });

  it("labels the device metrics from the API label until a translation exists", () => {
    const page = setup({}, "");
    for (const [key, label] of [
      ["privileged_device_coverage", "Privileged device coverage"],
      ["device_posture_pass_rate", "Device posture pass rate"],
      ["silent_operator_devices", "Silent operator devices"],
    ]) {
      expect(page.metricLabel({ ...scorecard.metrics[1], key, label })).toBe(label);
    }
  });

  it("keeps a pillar the client does not know, after the known ones", () => {
    const page = setup({}, "");
    const groups = page.group([
      { ...scorecard.metrics[1], pillar: "network" as never, key: "segmentation" },
      scorecard.metrics[0],
    ]);
    expect(groups.map((group) => group.pillar)).toEqual(["identity", "network"]);
    expect(groups[1].label).toBe("network");
  });

  it("formats values by unit and labels status with text, not colour alone", () => {
    const page = setup({}, "");
    expect(page.formatValue(87.456, "%")).toBe("87.5%");
    expect(page.formatValue(100, "%")).toBe("100.0%");
    expect(page.formatValue(2.4, "count")).toBe("2");
    expect(page.formatValue(1, "bool")).toBe("Yes");
    expect(page.formatValue(0, "bool")).toBe("No");
    expect(page.statusLabel("green")).toBe("On target");
    expect(page.statusLabel("amber")).toBe("Needs attention");
    expect(page.statusLabel("red")).toBe("Off target");
    expect(page.statusIcon("red")).toBe("✕");
    expect(page.tone("amber")).toBe("warning");
  });

  it("renders the overall status and one row per metric", async () => {
    setup({});
    const fixture = TestBed.createComponent(ZeroTrustScorecardPageComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    const element: HTMLElement = fixture.nativeElement;

    const rows = Array.from(element.querySelectorAll("tr[data-metric]"));
    expect(rows.map((row) => row.getAttribute("data-metric"))).toEqual([
      "privileged_passkey_coverage",
      "stale_agent_devices",
      "device_posture_compliance",
      "overdue_access_reviews",
      "audit_chain_integrity",
    ]);
    const unknown = element.querySelector('tr[data-metric="device_posture_compliance"]')!;
    expect(unknown.textContent).toContain("Device posture compliance");
    expect(unknown.textContent).toContain("50.0%");
    expect(unknown.textContent).toContain("95.0%");
    expect(unknown.textContent).toContain("Off target");
    expect(unknown.textContent).toContain("new metric");
    expect(element.querySelector(".summary")?.textContent).toContain("Needs attention");
    expect(element.querySelectorAll("h2").length).toBe(4);
  });

  it("shows an error message for a failed read and the no-access state for 403", () => {
    const failed = setup({ getScorecard: () => throwError(() => new HttpErrorResponse({ status: 500 })) }, "");
    failed.ngOnInit();
    expect(failed.message).toBe("Unable to load the Zero Trust scorecard (HTTP 500).");
    expect(failed.forbidden).toBeFalse();
    expect(failed.loading).toBeFalse();

    TestBed.resetTestingModule();
    const refused = setup({ getScorecard: () => throwError(() => new HttpErrorResponse({ status: 403 })) }, "");
    refused.ngOnInit();
    expect(refused.forbidden).toBeTrue();
    expect(refused.message).toBe("");
    expect(refused.groups).toEqual([]);
  });

  it("shows the empty state when the API returns no metrics", () => {
    const page = setup({ getScorecard: () => of({ ...scorecard, metrics: [] }) }, "");
    page.ngOnInit();
    expect(page.scorecard).not.toBeNull();
    expect(page.groups).toEqual([]);
  });
});
