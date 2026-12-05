import { DOCUMENT, isPlatformBrowser } from "@angular/common";
import { Injectable, PLATFORM_ID, inject, signal } from "@angular/core";
import {
  hisHopeTypographyCssVariables,
} from "../contracts/his-hope-typography.contract";
import {
  DEFAULT_HIS_HOPE_DESIGN_PRESET,
  HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION,
} from "../presets/default-design-preset";
import {
  HisHopeDesignPreset,
  HisHopeDesignPresetId,
} from "../presets/design-preset.model";

export type HisHopeTheme = "light" | "dark" | "system";
export type HisHopeResolvedTheme = "light" | "dark";
export type HisHopePlatform = "mobile" | "desktop";

type HisHopePresetRegistry = Readonly<
  Record<HisHopeDesignPresetId, HisHopeDesignPreset>
>;

/** Last applied non-default preset, so a reload can apply it before the registry loads. */
const PRESET_DEFINITION_STORAGE_KEY = "hh-ui-preset-definition";

@Injectable({ providedIn: "root" })
export class HisHopeThemeService {
  private readonly document = inject(DOCUMENT);
  private readonly platformId = inject(PLATFORM_ID);
  readonly theme = signal<HisHopeTheme>("system");
  readonly resolvedTheme = signal<HisHopeResolvedTheme>("light");
  readonly highContrast = signal(false);
  readonly preset = signal<HisHopeDesignPresetId>(
    DEFAULT_HIS_HOPE_DESIGN_PRESET,
  );
  private systemMediaQuery?: MediaQueryList;
  private syncChannel?: BroadcastChannel;
  /** Preset whose variables are on the document; the default until another one is applied. */
  private activePreset: HisHopeDesignPreset =
    HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION;
  private presetRegistry?: HisHopePresetRegistry;
  private presetRegistryLoad?: Promise<HisHopePresetRegistry>;
  /** Bumped on every preset request so a slow registry load cannot override a newer choice. */
  private presetRequest = 0;

  constructor() {
    if (isPlatformBrowser(this.platformId)) {
      this.systemMediaQuery = window.matchMedia("(prefers-color-scheme: dark)");
      this.systemMediaQuery.addEventListener("change", () => {
        if (this.theme() === "system") this.applyThemeAttribute("system");
      });
      if ("BroadcastChannel" in window) {
        this.syncChannel = new BroadcastChannel("his-hope-preferences");
        this.syncChannel.onmessage = ({ data }) => {
          if (
            data?.type === "theme" &&
            (data.theme === "light" ||
              data.theme === "dark" ||
              data.theme === "system")
          )
            this.setTheme(data.theme, false);
          if (data?.type === "contrast" && typeof data.enabled === "boolean")
            this.setHighContrast(data.enabled, false);
          if (data?.type === "preset" && typeof data.preset === "string")
            void this.setPreset(data.preset as HisHopeDesignPresetId, false);
        };
      }
    }
    this.restore();
  }

  setTheme(theme: HisHopeTheme, broadcast = true): void {
    this.theme.set(theme);
    if (!isPlatformBrowser(this.platformId)) return;
    this.applyThemeAttribute(theme);
    localStorage.setItem("hh-theme", theme);
    if (broadcast) this.syncChannel?.postMessage({ type: "theme", theme });
  }

  setHighContrast(enabled: boolean, broadcast = true): void {
    this.highContrast.set(enabled);
    if (!isPlatformBrowser(this.platformId)) return;
    this.applyContrastAttribute(enabled);
    localStorage.setItem("hh-contrast", String(enabled));
    if (broadcast) this.syncChannel?.postMessage({ type: "contrast", enabled });
  }

  /**
   * Switches the active design preset. The default preset applies
   * synchronously; any other preset is applied once the preset registry
   * (`@his-hope/frontend-foundation/presets`) has loaded. The returned
   * promise settles when the preset is on the document. Unknown ids fall
   * back to the default preset.
   */
  setPreset(preset: HisHopeDesignPresetId, broadcast = true): Promise<void> {
    const request = ++this.presetRequest;
    const immediate = this.resolvePresetSync(preset, false);
    if (immediate) {
      this.selectPreset(immediate, broadcast);
      return Promise.resolve();
    }
    return this.resolvePreset(preset).then((selected) => {
      if (request === this.presetRequest) this.selectPreset(selected, broadcast);
    });
  }

  /**
   * Loads every registered preset (for pickers such as `hh-preset-switcher`).
   * The registry is fetched once and cached.
   */
  async loadPresets(): Promise<readonly HisHopeDesignPreset[]> {
    return Object.values(await this.loadPresetRegistry());
  }

  /** Applies `[data-platform]` for mobile density/type overrides. */
  setPlatform(platform: HisHopePlatform | null): void {
    if (!isPlatformBrowser(this.platformId)) return;
    const root = this.document.documentElement;
    if (platform) root.dataset["platform"] = platform;
    else root.removeAttribute("data-platform");
  }

  restore(): void {
    if (!isPlatformBrowser(this.platformId)) return;
    const storedTheme = localStorage.getItem("hh-theme") as HisHopeTheme | null;
    const storedContrast = localStorage.getItem("hh-contrast");
    const queryPreset = new URLSearchParams(window.location.search).get("ui");
    const storedPreset = queryPreset ?? localStorage.getItem("hh-ui-preset");
    this.theme.set(
      storedTheme === "light" ||
        storedTheme === "dark" ||
        storedTheme === "system"
        ? storedTheme
        : "system",
    );
    this.highContrast.set(storedContrast === "true");
    // Apply a preset synchronously so the first paint is already styled: the
    // default, a loaded registry entry, or the last applied preset cached in
    // storage. Anything else is applied once the registry loads.
    const request = ++this.presetRequest;
    const exact = this.resolvePresetSync(storedPreset, true);
    const immediate = exact ?? HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION;
    this.preset.set(immediate.id);
    // Preset attributes first, then one pass of variables for the resolved theme.
    this.activatePreset(immediate);
    this.applyContrastAttribute(this.highContrast());
    this.applyThemeAttribute(this.theme());
    // Re-resolve through the registry unless the preset came from it, so a
    // cached definition picks up changes and unknown ids settle on the default.
    const fromRegistry =
      immediate.id === DEFAULT_HIS_HOPE_DESIGN_PRESET ||
      this.presetRegistry?.[immediate.id] === immediate;
    if (fromRegistry && exact) return;
    void this.resolvePreset(storedPreset).then((selected) => {
      if (request !== this.presetRequest) return;
      this.preset.set(selected.id);
      this.activatePreset(selected);
      this.applyThemeAttribute(this.theme());
    });
  }

  private selectPreset(selected: HisHopeDesignPreset, broadcast: boolean): void {
    this.preset.set(selected.id);
    if (!isPlatformBrowser(this.platformId)) return;
    this.activatePreset(selected);
    this.applyThemeAttribute(this.theme());
    localStorage.setItem("hh-ui-preset", selected.id);
    if (broadcast)
      this.syncChannel?.postMessage({ type: "preset", preset: selected.id });
  }

  /**
   * Resolves a preset without loading anything: the default, a preset from
   * the loaded registry or, when `allowCached`, the cached last preset.
   * Returns `undefined` when the registry is needed.
   */
  private resolvePresetSync(
    id: string | null | undefined,
    allowCached: boolean,
  ): HisHopeDesignPreset | undefined {
    if (!id || id === DEFAULT_HIS_HOPE_DESIGN_PRESET)
      return HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION;
    if (this.presetRegistry)
      return (
        this.presetRegistry[id as HisHopeDesignPresetId] ??
        HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION
      );
    return allowCached ? this.readCachedPreset(id) : undefined;
  }

  /** Resolves a preset id through the registry, falling back to the default. */
  private async resolvePreset(
    id: string | null | undefined,
  ): Promise<HisHopeDesignPreset> {
    if (!id || id === DEFAULT_HIS_HOPE_DESIGN_PRESET)
      return HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION;
    try {
      const registry = await this.loadPresetRegistry();
      return (
        registry[id as HisHopeDesignPresetId] ??
        HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION
      );
    } catch (error) {
      // A failed chunk load must not leave the app unstyled: keep the default.
      console.error("Failed to load the design preset registry", error);
      return HIS_HOPE_DEFAULT_DESIGN_PRESET_DEFINITION;
    }
  }

  private loadPresetRegistry(): Promise<HisHopePresetRegistry> {
    if (this.presetRegistry) return Promise.resolve(this.presetRegistry);
    this.presetRegistryLoad ??= import(
      "@his-hope/frontend-foundation/presets"
    ).then(
      (module) => (this.presetRegistry = module.HIS_HOPE_DESIGN_PRESETS),
      (error: unknown) => {
        // Allow a later call to retry, for example after a deploy finished.
        this.presetRegistryLoad = undefined;
        throw error;
      },
    );
    return this.presetRegistryLoad;
  }

  /** Records the preset whose variables the theme pass applies, and sets its attributes. */
  private activatePreset(preset: HisHopeDesignPreset): void {
    this.activePreset = preset;
    if (!isPlatformBrowser(this.platformId)) return;
    this.applyPresetAttributes(preset);
    this.cachePreset(preset);
  }

  private cachePreset(preset: HisHopeDesignPreset): void {
    try {
      if (preset.id === DEFAULT_HIS_HOPE_DESIGN_PRESET)
        localStorage.removeItem(PRESET_DEFINITION_STORAGE_KEY);
      else
        localStorage.setItem(
          PRESET_DEFINITION_STORAGE_KEY,
          JSON.stringify(preset),
        );
    } catch {
      // Storage may be full or disabled; the registry load still applies the preset.
    }
  }

  private readCachedPreset(id: string): HisHopeDesignPreset | undefined {
    try {
      const raw = localStorage.getItem(PRESET_DEFINITION_STORAGE_KEY);
      if (!raw) return undefined;
      const cached = JSON.parse(raw) as Partial<HisHopeDesignPreset> | null;
      const isComplete =
        cached?.id === id &&
        typeof cached.tokens === "object" &&
        typeof cached.typography === "object" &&
        typeof cached.typography?.scale === "object" &&
        typeof cached.layout === "object" &&
        typeof cached.components === "object";
      return isComplete ? (cached as HisHopeDesignPreset) : undefined;
    } catch {
      return undefined;
    }
  }

  private applyThemeAttribute(theme: HisHopeTheme): void {
    const root = this.document.documentElement;
    const resolvedTheme: HisHopeResolvedTheme =
      theme === "system"
        ? this.systemMediaQuery?.matches
          ? "dark"
          : "light"
        : theme;
    this.resolvedTheme.set(resolvedTheme);
    root.dataset["theme"] = resolvedTheme;
    root.dataset["themeMode"] = theme;
    if (isPlatformBrowser(this.platformId)) {
      // Full preset variables (type, layout, light colors), then dark overrides.
      const selected = this.activePreset;
      this.applyPresetVariables(selected);
      if (resolvedTheme === "dark") this.applyDarkVariables(selected);
    }
    // Keep body compatibility for feature styles that predate the root theme contract.
    if (this.document.body) {
      this.document.body.dataset["theme"] = resolvedTheme;
      this.document.body.dataset["themeMode"] = theme;
    }
  }

  private applyContrastAttribute(enabled: boolean): void {
    if (enabled) this.document.documentElement.dataset["contrast"] = "high";
    else this.document.documentElement.removeAttribute("data-contrast");
  }

  private applyPresetAttributes(preset: HisHopeDesignPreset): void {
    const root = this.document.documentElement;
    root.dataset["uiPreset"] = preset.id;
    root.dataset["uiButtonStyle"] = preset.components.button;
    root.dataset["uiTableStyle"] = preset.components.table;
    root.dataset["uiNavStyle"] = preset.components.navigation;
  }

  private applyPresetVariables(preset: HisHopeDesignPreset): void {
    const root = this.document.documentElement;
    const cssVars: Record<string, string> = {
      "--bg-warm": preset.tokens.canvas,
      "--surface-white": preset.tokens.surface,
      "--surface-muted": preset.tokens.surfaceMuted,
      "--text-primary": preset.tokens.ink,
      "--text-secondary": preset.tokens.inkMuted,
      "--border-default": preset.tokens.border,
      "--color-primary": preset.tokens.primary,
      "--color-primary-hover": preset.tokens.primaryHover,
      "--color-primary-soft": preset.tokens.primarySoft,
      "--color-on-primary": this.getOnColor(preset.tokens.primary),
      "--color-focus": preset.tokens.focus,
      "--shell-header-bg": preset.tokens.header,
      "--font-sans": preset.typography.body,
      "--font-body": preset.typography.body,
      "--font-display": preset.typography.display,
      "--font-mono": preset.typography.mono,
      ...hisHopeTypographyCssVariables(preset.typography.scale),
      "--font-weight-regular": preset.typography.weight,
      "--leading-body": preset.typography.lineHeight,
      "--leading-tight": preset.typography.lineHeightTight,
      "--shell-sidebar-width": preset.layout.sidebarWidth,
      "--max-width-container": preset.layout.contentMaxWidth,
      "--control-height": preset.layout.controlHeight,
      "--radius-card": preset.layout.cardRadius,
      "--radius-button": preset.layout.buttonRadius,
      "--radius-input": preset.layout.inputRadius,
    };
    Object.entries(cssVars).forEach(([name, value]) =>
      root.style.setProperty(name, value),
    );
  }

  private applyDarkVariables(preset: HisHopeDesignPreset): void {
    const root = this.document.documentElement;
    const cssVars: Record<string, string> = {
      "--bg-warm": preset.tokens.darkCanvas,
      "--surface-white": preset.tokens.darkSurface,
      "--surface-muted": preset.tokens.darkSurfaceMuted,
      "--text-primary": preset.tokens.darkInk,
      "--text-secondary": preset.tokens.darkInkMuted,
      "--border-default": preset.tokens.darkBorder,
      "--color-primary": preset.tokens.darkPrimary,
      "--color-primary-hover": preset.tokens.darkPrimaryHover,
      "--color-primary-soft": preset.tokens.darkPrimarySoft,
      "--color-focus": preset.tokens.darkFocus,
      "--shell-header-bg": preset.tokens.darkHeader,
      "--color-on-primary": preset.tokens.darkOnPrimary,
    };
    Object.entries(cssVars).forEach(([name, value]) =>
      root.style.setProperty(name, value),
    );
  }

  private getOnColor(background: string): string {
    const value = background.trim().replace(/^#/, "");
    if (!/^[0-9a-f]{6}$/i.test(value)) return "var(--surface-white)";
    const channels = [0, 2, 4].map((offset) =>
      Number.parseInt(value.slice(offset, offset + 2), 16) / 255,
    );
    const luminance = channels.reduce((sum, channel, index) => {
      const linear = channel <= 0.03928
        ? channel / 12.92
        : Math.pow((channel + 0.055) / 1.055, 2.4);
      return sum + linear * [0.2126, 0.7152, 0.0722][index];
    }, 0);
    return luminance > 0.179
      ? "var(--text-primary)"
      : "var(--surface-white)";
  }
}
