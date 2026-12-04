import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { OperatorConfirmService } from "./operator-confirm.service";
import { operatorGovernanceTranslations } from "../i18n/operator-governance-translations";

describe("OperatorConfirmService", () => {
  let service: OperatorConfirmService;
  let i18n: HisHopeI18nService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    i18n = TestBed.inject(HisHopeI18nService);
    for (const [locale, translations] of Object.entries(operatorGovernanceTranslations)) {
      i18n.registerTranslations(locale, translations);
    }
    i18n.setLocale("vi-VN", false);
    service = TestBed.inject(OperatorConfirmService);
  });

  it("asks the translated question for an irreversible action and resolves true on confirm", async () => {
    const answer = service.confirmAction("rejectDeviation");
    const pending = service.pending();
    expect(pending?.title).toBe("Từ chối sai lệch này?");
    expect(pending?.confirmLabel).toBe("Từ chối");
    expect(pending?.danger).toBeTrue();

    service.settle(true);
    expect(await answer).toBeTrue();
    expect(service.pending()).toBeNull();
  });

  it("resolves false on cancel", async () => {
    const answer = service.confirmAction("approveRecipe");
    expect(service.pending()?.danger).toBeUndefined();
    service.settle(false);
    expect(await answer).toBeFalse();
  });

  it("returns the trimmed reason with the answer", async () => {
    const answer = service.ask({ title: "t", message: "m", confirmLabel: "c", reason: "required" });
    service.settle(true, "  Lô bị nhiễm  ");
    expect(await answer).toEqual({ confirmed: true, reason: "Lô bị nhiễm" });
  });

  it("cancels an open question when a new one is asked", async () => {
    const first = service.ask({ title: "first", message: "m", confirmLabel: "c" });
    const second = service.ask({ title: "second", message: "m", confirmLabel: "c" });

    expect(await first).toEqual({ confirmed: false, reason: "" });
    expect(service.pending()?.title).toBe("second");
    service.settle(true);
    expect((await second).confirmed).toBeTrue();
  });

  it("ignores settle when nothing is pending", () => {
    expect(() => service.settle(true)).not.toThrow();
    expect(service.pending()).toBeNull();
  });
});
