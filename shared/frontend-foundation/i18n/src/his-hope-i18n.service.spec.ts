import { ApplicationInitStatus } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HisHopeTranslationDictionary } from "@his-hope/frontend-foundation/contracts";
import { HisHopeI18nService } from "./his-hope-i18n.service";
import { provideHisHopeI18n } from "./his-hope-i18n.providers";
import { HIS_HOPE_I18N_CONFIG, HisHopeI18nConfig } from "./his-hope-i18n.config";
import {
  HIS_HOPE_I18N_NAMESPACES,
  cachedHisHopeDictionary,
  preloadHisHopeDictionaries,
  resetHisHopeDictionaryCacheForTesting,
} from "./dictionaries/his-hope-dictionary-loader";
import { dictionary as enCore } from "./dictionaries/en/core";
import { dictionary as enAdmin } from "./dictionaries/en/admin";
import { dictionary as enCustomerPortal } from "./dictionaries/en/customer-portal";
import { dictionary as enMobile } from "./dictionaries/en/mobile";
import { dictionary as enClinical } from "./dictionaries/en/clinical";
import { dictionary as viCore } from "./dictionaries/vi-vn/core";
import { dictionary as viAdmin } from "./dictionaries/vi-vn/admin";
import { dictionary as viCustomerPortal } from "./dictionaries/vi-vn/customer-portal";
import { dictionary as viMobile } from "./dictionaries/vi-vn/mobile";
import { dictionary as viClinical } from "./dictionaries/vi-vn/clinical";

function leafKeys(value: unknown, prefix = ""): string[] {
  if (!value || typeof value !== "object") return prefix ? [prefix] : [];
  return Object.entries(value).flatMap(([key, child]) =>
    leafKeys(child, prefix ? `${prefix}.${key}` : key),
  );
}

function clearPreferences(): void {
  localStorage.removeItem("hh-locale");
  document.documentElement.lang = "";
}

function createService(config?: HisHopeI18nConfig): HisHopeI18nService {
  TestBed.configureTestingModule({
    providers: [
      HisHopeI18nService,
      ...(config ? [{ provide: HIS_HOPE_I18N_CONFIG, useValue: config }] : []),
    ],
  });
  return TestBed.inject(HisHopeI18nService);
}

describe("HisHopeI18nService", () => {
  let service: HisHopeI18nService;

  beforeEach(async () => {
    clearPreferences();
    await preloadHisHopeDictionaries();
    service = createService();
  });

  afterEach(clearPreferences);

  it("defaults to vi-VN when nothing is stored and the document has no explicit locale", () => {
    expect(service.locale()).toBe("vi-VN");
  });

  it("resolves a nested key from the active dictionary", () => {
    expect(service.t("common.search")).toBe("Tìm kiếm");
  });

  it("keeps operator shell and traceability labels localized in Vietnamese", () => {
    // The foundation keeps this label under admin; the operator adds customerPortal.selectWorkspace itself.
    expect(service.t("admin.selectWorkspace")).toBe(
      "Chọn không gian làm việc",
    );
    expect(service.t("customerPortal.eventReceipts")).toBe("Sự kiện nhập kho");
    expect(service.t("customerPortal.traceabilitySections")).toBe(
      "Các phân hệ truy xuất nguồn gốc",
    );
  });

  it("falls back to the provided fallback text for unknown keys", () => {
    expect(service.t("nope.missing", "Default text")).toBe("Default text");
  });

  it("falls back to the key itself when no fallback argument is given", () => {
    expect(service.t("nope.missing")).toBe("nope.missing");
  });

  it("ignores remote translations whose value equals the key and uses the bundled dictionary", () => {
    service.setLocale("en");
    service.registerTranslations("en-US", {
      "customerPortal.manufacturingLots": "customerPortal.manufacturingLots",
    });
    expect(service.t("customerPortal.manufacturingLots", "Lots")).toBe("Lots");
  });

  it("prefers bundled locale text when remote echoes the English dictionary", () => {
    service.setLocale("vi-VN");
    service.registerTranslations("vi-VN", {
      "customerPortal.dashboardTitle": "Dashboard",
    });
    expect(service.t("customerPortal.dashboardTitle", "Dashboard")).toBe(
      "Bảng điều khiển",
    );
  });

  it("lets a translated remote value override the bundled text", () => {
    service.registerTranslations("vi-VN", { "common.search": "Tra cứu" });
    expect(service.t("common.search")).toBe("Tra cứu");
  });

  it("keeps English and Vietnamese dictionaries structurally in sync, group by group", () => {
    const groups: [HisHopeTranslationDictionary, HisHopeTranslationDictionary][] = [
      [viCore, enCore],
      [viAdmin, enAdmin],
      [viCustomerPortal, enCustomerPortal],
      [viMobile, enMobile],
      [viClinical, enClinical],
    ];
    for (const [vi, en] of groups)
      expect(leafKeys(vi).sort()).toEqual(leafKeys(en).sort());
  });

  it("assigns every key to exactly one group", () => {
    const all = [enCore, enAdmin, enCustomerPortal, enMobile, enClinical].flatMap(
      (group) => leafKeys(group),
    );
    expect(new Set(all).size).toBe(all.length);
  });

  it("canonicalizes direct English remote registrations to the API locale", () => {
    service.setLocale("en");
    service.registerTranslations("en", {
      "customerPortal.manufacturingLots": "Manufacturing lots",
    });
    expect(service.t("customerPortal.manufacturingLots")).toBe(
      "Manufacturing lots",
    );
  });

  it("interpolates {{param}} placeholders", () => {
    service.registerLocale("test-locale", { greeting: "Hello {{name}}" });
    service.setLocale("test-locale");
    expect(service.t("greeting", "greeting", { name: "Ada" })).toBe(
      "Hello Ada",
    );
  });

  it("switches locale and persists the choice", () => {
    service.setLocale("en");
    expect(service.locale()).toBe("en");
    expect(service.t("common.search")).toBe("Search");
    expect(localStorage.getItem("hh-locale")).toBe("en");
  });

  it("ignores an unregistered locale", () => {
    service.setLocale("en");
    service.setLocale("fr-does-not-exist");
    expect(service.locale()).toBe("en");
  });

  it("formats numbers using the active locale", () => {
    service.setLocale("en");
    expect(service.formatNumber(1234.5)).toBe("1,234.5");
  });

  it("exposes canonical API locale and formats currency with the selected ISO code", () => {
    service.setLocale("en");
    service.setCurrency("USD");
    expect(service.apiLocale()).toBe("en-US");
    expect(service.formatCurrency(1234.5, "USD")).toContain("1,234.50");
  });

  it("resolves a plural form and interpolates the count", () => {
    service.registerLocale("plural-test", {
      items: { one: "{{count}} item", other: "{{count}} items" },
    });
    service.setLocale("plural-test");
    expect(service.plural("items", 1)).toBe("1 item");
    expect(service.plural("items", 5)).toBe("5 items");
  });

  describe("app translations and locale aliases", () => {
    beforeEach(() => TestBed.resetTestingModule());

    it("loads app translations lazily, before ready() resolves", async () => {
      const appService = createService({
        translations: [
          () =>
            Promise.resolve({
              "vi-VN": { "app.only": "Chỉ trong ứng dụng" },
              "en-US": { "app.only": "App only" },
            }),
        ],
      });
      await appService.ready();
      expect(appService.t("app.only", "Fallback")).toBe("Chỉ trong ứng dụng");
      appService.setLocale("en");
      expect(appService.t("app.only", "Fallback")).toBe("App only");
    });

    it("lets server translations override app translations unless they echo English", async () => {
      const appService = createService({
        translations: [
          () =>
            Promise.resolve([
              { "vi-VN": { "app.title": "Tiêu đề" }, "en-US": { "app.title": "Title" } },
            ]),
        ],
      });
      await appService.ready();
      appService.registerTranslations("vi-VN", { "app.title": "Title" });
      expect(appService.t("app.title")).toBe("Tiêu đề");
      appService.registerTranslations("vi-VN", { "app.title": "Tiêu đề mới" });
      expect(appService.t("app.title")).toBe("Tiêu đề mới");
    });

    it("still resolves ready() when an app translation loader fails", async () => {
      const error = spyOn(console, "error");
      const appService = createService({
        translations: [() => Promise.reject(new Error("chunk failed"))],
      });
      await appService.ready();
      expect(error).toHaveBeenCalled();
      expect(appService.t("common.search")).toBe("Tìm kiếm");
    });

    it("serves an alias locale from a bundled dictionary", () => {
      const appService = createService({ localeAliases: { "en-US": "en" } });
      appService.setLocale("en-US");
      expect(appService.locale()).toBe("en-US");
      expect(appService.apiLocale()).toBe("en-US");
      expect(appService.t("common.search")).toBe("Search");
    });
  });

  describe("lazy dictionary loading", () => {
    beforeEach(() => {
      TestBed.resetTestingModule();
      resetHisHopeDictionaryCacheForTesting();
    });

    afterEach(() => preloadHisHopeDictionaries());

    it("shows fallback texts until the active locale arrives, then bumps the version", async () => {
      const lazy = createService();
      expect(lazy.locale()).toBe("vi-VN");
      expect(lazy.t("common.search", "Search")).toBe("Search");
      const before = lazy.version();
      await lazy.ready();
      expect(lazy.t("common.search", "Search")).toBe("Tìm kiếm");
      expect(lazy.version()).toBeGreaterThan(before);
    });

    it("downloads only the configured groups of the active locale", async () => {
      const lazy = createService({ namespaces: ["core"] });
      await lazy.ready();
      expect(cachedHisHopeDictionary("vi-VN", "core")).toBeDefined();
      for (const namespace of HIS_HOPE_I18N_NAMESPACES.filter((name) => name !== "core"))
        expect(cachedHisHopeDictionary("vi-VN", namespace)).toBeUndefined();
      expect(cachedHisHopeDictionary("en", "core")).toBeUndefined();
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
      // Shared components render these admin.* keys, so they are part of core.
      expect(lazy.t("admin.save")).toBe("Lưu");
      expect(lazy.t("customerPortal.selectWorkspace", "Select workspace")).toBe(
        "Select workspace",
      );
    });

    it("restores the stored locale and loads only that locale", async () => {
      localStorage.setItem("hh-locale", "en");
      const lazy = createService({ namespaces: ["core"] });
      expect(lazy.locale()).toBe("en");
      await lazy.ready();
      expect(lazy.t("common.search")).toBe("Search");
      expect(cachedHisHopeDictionary("vi-VN", "core")).toBeUndefined();
    });

    it("keeps the current texts while another locale downloads, then switches", async () => {
      const lazy = createService({ namespaces: ["core"] });
      await lazy.ready();
      const switching = lazy.setLocale("en");
      expect(lazy.locale()).toBe("vi-VN");
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
      const before = lazy.version();
      await switching;
      expect(lazy.locale()).toBe("en");
      expect(lazy.t("common.search")).toBe("Search");
      expect(lazy.version()).toBeGreaterThan(before);
      expect(localStorage.getItem("hh-locale")).toBe("en");
      // Switching back is synchronous: vi-VN is already in memory.
      lazy.setLocale("vi-VN");
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
    });

    it("lets the latest locale request win over one still downloading", async () => {
      const lazy = createService({ namespaces: ["core"] });
      await lazy.ready();
      const slow = lazy.setLocale("en");
      lazy.setLocale("vi-VN");
      await slow;
      expect(lazy.locale()).toBe("vi-VN");
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
    });

    it("keeps bundled text for a remote value until English arrives, then applies the override rule", async () => {
      const lazy = createService({ namespaces: ["core"] });
      await lazy.ready();
      expect(cachedHisHopeDictionary("en", "core")).toBeUndefined();
      lazy.registerTranslations("vi-VN", {
        "common.search": "Tra cứu",
        "common.cancel": "Cancel",
      });
      // English is not in memory yet, so the bundled text wins for now.
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
      const before = lazy.version();
      await lazy.loadLocale("en");
      await Promise.resolve();
      expect(cachedHisHopeDictionary("en", "core")).toBeDefined();
      expect(lazy.version()).toBeGreaterThan(before);
      expect(lazy.t("common.search")).toBe("Tra cứu");
      // "Cancel" is the English text, i.e. an untranslated server value.
      expect(lazy.t("common.cancel")).toBe("Hủy");
    });

    it("does not download English for English or empty remote registrations", async () => {
      const lazy = createService({ namespaces: ["core"] });
      await lazy.ready();
      lazy.registerTranslations("vi-VN", {});
      lazy.registerTranslations("en-US", { "common.search": "Find" });
      await new Promise((resolve) => setTimeout(resolve));
      expect(cachedHisHopeDictionary("en", "core")).toBeUndefined();
    });

    it("waits for the active dictionary in the app initializer", async () => {
      TestBed.configureTestingModule({
        providers: [provideHisHopeI18n({ namespaces: ["core", "admin"] })],
      });
      await TestBed.inject(ApplicationInitStatus).donePromise;
      const lazy = TestBed.inject(HisHopeI18nService);
      expect(lazy.t("common.search")).toBe("Tìm kiếm");
      expect(lazy.t("admin.users")).toBe("Người dùng");
      expect(cachedHisHopeDictionary("vi-VN", "admin")).toBeDefined();
      expect(cachedHisHopeDictionary("vi-VN", "customerPortal")).toBeUndefined();
    });
  });

  describe("Intl formatter cache", () => {
    afterEach(() => localStorage.removeItem("hh-timezone"));

    it("reuses one DateTimeFormat per locale, time zone and options", () => {
      service.setLocale("en");
      service.setTimeZone("UTC");
      const construct = spyOn(Intl, "DateTimeFormat").and.callThrough();
      const date = new Date(Date.UTC(2026, 0, 15, 12, 30));
      const first = service.formatDate(date, { dateStyle: "medium" });
      for (let index = 0; index < 50; index++)
        expect(service.formatDate(date, { dateStyle: "medium" })).toBe(first);
      expect(construct).toHaveBeenCalledTimes(1);

      service.formatDate(date, { dateStyle: "short" });
      expect(construct).toHaveBeenCalledTimes(2);
    });

    it("keys date formatters by time zone", () => {
      service.setLocale("en");
      const date = new Date(Date.UTC(2026, 0, 15, 23, 30));
      service.setTimeZone("UTC");
      const utc = service.formatDate(date, { dateStyle: "short", timeStyle: "short" });
      service.setTimeZone("Asia/Ho_Chi_Minh");
      const hcm = service.formatDate(date, { dateStyle: "short", timeStyle: "short" });
      expect(utc).toContain("11:30");
      expect(hcm).toContain("6:30");
      expect(hcm).not.toBe(utc);
    });

    it("reuses number and currency formatters and rebuilds them after a locale change", () => {
      service.setLocale("en");
      const construct = spyOn(Intl, "NumberFormat").and.callThrough();
      for (let index = 0; index < 20; index++) {
        service.formatNumber(1234.5);
        service.formatCurrency(1234.5, "USD");
      }
      expect(construct).toHaveBeenCalledTimes(2);
      expect(service.formatNumber(1234.5)).toBe("1,234.5");

      service.setLocale("vi-VN");
      expect(service.formatNumber(1234.5)).toBe("1.234,5");
      expect(construct).toHaveBeenCalledTimes(3);
    });

    it("bumps the version on locale changes and dictionary registration", () => {
      const start = service.version();
      service.setLocale("en");
      service.registerTranslations("en", { "x.y": "z" });
      service.registerLocale("extra", { a: "b" });
      expect(service.version()).toBe(start + 3);
    });
  });
});
