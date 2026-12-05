import { TestBed } from "@angular/core/testing";
import { FormControl, Validators } from "@angular/forms";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeValidationMessageRegistry } from "./his-hope-validation-message-registry";

describe("HisHopeValidationMessageRegistry", () => {
  afterEach(() => localStorage.removeItem("hh-locale"));

  it("prefers required messages when multiple errors exist", () => {
    // The registry injects HisHopeI18nService, so it must come from an injector.
    TestBed.inject(HisHopeI18nService).setLocale("en", false);
    const registry = TestBed.inject(HisHopeValidationMessageRegistry);
    const control = new FormControl("", Validators.required);
    control.setErrors({ required: true, httpsUri: true });
    control.markAsTouched();

    expect(registry.forControl(control)).toBe("This field is required.");
    expect(
      registry.forControl(control, {
        required: "Mã ứng dụng là bắt buộc.",
        httpsUri: "Chỉ dùng URI HTTPS.",
      }),
    ).toBe("Mã ứng dụng là bắt buộc.");
  });
});
