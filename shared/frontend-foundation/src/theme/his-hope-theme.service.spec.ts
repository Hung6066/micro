import { TestBed } from "@angular/core/testing";
import { HIS_HOPE_DESIGN_PRESETS } from "../presets/design-presets";
import { DEFAULT_HIS_HOPE_DESIGN_PRESET } from "../presets/default-design-preset";
import { HisHopeThemeService } from "./his-hope-theme.service";

const STORAGE_KEYS = ["hh-theme", "hh-contrast", "hh-ui-preset", "hh-ui-preset-definition"];

describe("HisHopeThemeService presets", () => {
  const root = document.documentElement;

  const createService = (): HisHopeThemeService => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({});
    return TestBed.inject(HisHopeThemeService);
  };

  beforeEach(() => {
    STORAGE_KEYS.forEach((key) => localStorage.removeItem(key));
  });

  afterEach(() => {
    STORAGE_KEYS.forEach((key) => localStorage.removeItem(key));
    root.removeAttribute("data-ui-preset");
    root.style.removeProperty("--color-primary");
    TestBed.resetTestingModule();
  });

  it("applies the default preset synchronously at startup", () => {
    const service = createService();
    const preset = HIS_HOPE_DESIGN_PRESETS[DEFAULT_HIS_HOPE_DESIGN_PRESET];

    expect(service.preset()).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);
    expect(root.dataset["uiPreset"]).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);
    const expectedPrimary =
      service.resolvedTheme() === "dark"
        ? preset.tokens.darkPrimary
        : preset.tokens.primary;
    expect(root.style.getPropertyValue("--color-primary")).toBe(expectedPrimary);
  });

  it("loads the registry before applying a non-default preset", async () => {
    const service = createService();
    service.setTheme("light", false);

    await service.setPreset("linear", false);

    expect(service.preset()).toBe("linear");
    expect(root.dataset["uiPreset"]).toBe("linear");
    expect(root.style.getPropertyValue("--color-primary")).toBe(
      HIS_HOPE_DESIGN_PRESETS.linear.tokens.primary,
    );
    expect(localStorage.getItem("hh-ui-preset")).toBe("linear");
  });

  it("falls back to the default preset for unknown ids", async () => {
    const service = createService();

    await service.setPreset("unknown" as never, false);

    expect(service.preset()).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);
  });

  it("keeps the latest choice when an earlier load finishes later", async () => {
    const service = createService();

    const slow = service.setPreset("linear", false);
    await service.setPreset(DEFAULT_HIS_HOPE_DESIGN_PRESET, false);
    await slow;

    expect(service.preset()).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);
    expect(root.dataset["uiPreset"]).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);
  });

  it("restores a cached non-default preset without waiting for the registry", async () => {
    localStorage.setItem("hh-theme", "light");
    await createService().setPreset("stripe", false);

    const restored = createService();

    // Applied synchronously from the cached definition.
    expect(restored.preset()).toBe("stripe");
    expect(root.dataset["uiPreset"]).toBe("stripe");
    expect(root.style.getPropertyValue("--color-primary")).toBe(
      HIS_HOPE_DESIGN_PRESETS.stripe.tokens.primary,
    );
  });

  it("starts on the default and switches once loaded when no cache exists", async () => {
    localStorage.setItem("hh-theme", "light");
    localStorage.setItem("hh-ui-preset", "notion");

    const service = createService();
    expect(root.dataset["uiPreset"]).toBe(DEFAULT_HIS_HOPE_DESIGN_PRESET);

    await service.loadPresets();
    await new Promise((resolve) => setTimeout(resolve));

    expect(service.preset()).toBe("notion");
    expect(root.dataset["uiPreset"]).toBe("notion");
  });

  it("lists every registered preset", async () => {
    const presets = await createService().loadPresets();

    expect(presets.map((preset): string => preset.id)).toEqual(
      Object.keys(HIS_HOPE_DESIGN_PRESETS),
    );
  });
});
