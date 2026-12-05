import { DOCUMENT, isPlatformBrowser } from "@angular/common";
import { Inject, Injectable, PLATFORM_ID, signal } from "@angular/core";
import { HisHopeTranslationDictionary } from "@his-hope/frontend-foundation/contracts";
import { hisHopeEn, hisHopeViVN } from "./dictionaries";

export type HisHopeLocale = string;

/** Upper bound on cached Intl formatters; the cache is cleared when exceeded. */
const HIS_HOPE_FORMATTER_CACHE_LIMIT = 256;

@Injectable({ providedIn: "root" })
export class HisHopeI18nService {
  readonly locale = signal<HisHopeLocale>("vi-VN");
  readonly timeZone = signal<string>("Asia/Ho_Chi_Minh");
  readonly currency = signal<string>("VND");
  private readonly translationVersion = signal(0);
  /**
   * Bumped whenever the active locale or any dictionary changes. Reading it
   * inside a template, `computed` or `effect` makes that consumer re-run on
   * locale switches and remote dictionary loads.
   */
  readonly version = this.translationVersion.asReadonly();
  private dictionary: HisHopeTranslationDictionary = hisHopeViVN;
  private readonly remoteDictionaries: Record<string, Record<string, string>> =
    {};
  private readonly document: Document;
  private readonly platformId: object;
  private readonly formatters = new Map<
    string,
    Intl.NumberFormat | Intl.DateTimeFormat
  >();
  private syncChannel?: BroadcastChannel;

  readonly dictionaries: Record<string, HisHopeTranslationDictionary> = {
    "vi-VN": hisHopeViVN,
    en: hisHopeEn,
  };

  constructor(
    @Inject(DOCUMENT) document: Document,
    @Inject(PLATFORM_ID) platformId: object,
  ) {
    this.document = document;
    this.platformId = platformId;
    if (isPlatformBrowser(this.platformId) && "BroadcastChannel" in window) {
      this.syncChannel = new BroadcastChannel("his-hope-preferences");
      this.syncChannel.onmessage = ({ data }) => {
        if (data?.type === "locale" && typeof data.locale === "string")
          this.setLocale(data.locale, false);
      };
    }
    this.restore();
    this.restoreRegionalPreferences();
  }

  setLocale(locale: HisHopeLocale, broadcast = true): void {
    const dictionary = this.dictionaries[locale];
    if (!dictionary) return;
    this.locale.set(locale);
    this.dictionary = dictionary;
    this.formatters.clear();
    this.bumpVersion();
    this.applyDocumentLocale(locale);
    if (isPlatformBrowser(this.platformId)) {
      localStorage.setItem("hh-locale", locale);
      if (broadcast) this.syncChannel?.postMessage({ type: "locale", locale });
    }
  }

  registerTranslations(
    locale: string,
    translations: Record<string, string>,
  ): void {
    const apiLocale = locale === "en" ? "en-US" : locale;
    this.remoteDictionaries[apiLocale] = {
      ...this.remoteDictionaries[apiLocale],
      ...translations,
    };
    this.bumpVersion();
  }

  apiLocale(): string {
    return this.locale() === "en" ? "en-US" : this.locale();
  }

  setTimeZone(timeZone: string): void {
    if (!timeZone.trim()) return;
    this.timeZone.set(timeZone);
    if (isPlatformBrowser(this.platformId))
      localStorage.setItem("hh-timezone", timeZone);
  }

  setCurrency(currency: string): void {
    const normalized = currency.trim().toUpperCase();
    if (!/^[A-Z]{3}$/.test(normalized)) return;
    this.currency.set(normalized);
    if (isPlatformBrowser(this.platformId))
      localStorage.setItem("hh-currency", normalized);
  }

  registerLocale(
    locale: HisHopeLocale,
    dictionary: HisHopeTranslationDictionary,
  ): void {
    this.dictionaries[locale] = dictionary;
    this.bumpVersion();
  }

  restore(): void {
    if (!isPlatformBrowser(this.platformId)) return;
    const stored = localStorage.getItem("hh-locale");
    const documentLocale = this.document.documentElement.lang;
    const locale =
      stored && this.dictionaries[stored]
        ? stored
        : documentLocale.toLowerCase().startsWith("en")
          ? "en"
          : "vi-VN";
    this.setLocale(locale, false);
  }

  configure(locale: string, dictionary?: HisHopeTranslationDictionary): void {
    if (dictionary) {
      this.locale.set(locale as HisHopeLocale);
      this.dictionary = dictionary;
      this.formatters.clear();
      this.bumpVersion();
      this.applyDocumentLocale(locale);
      return;
    }
    if (this.dictionaries[locale]) this.setLocale(locale);
  }

  t(
    key: string,
    fallback = key,
    params: Record<string, string | number> = {},
  ): string {
    this.translationVersion();
    const bundled = this.lookupDictionary(this.dictionary, key);
    const remoteValue = this.remoteDictionaries[this.apiLocale()]?.[key];
    let resolved = fallback;

    if (remoteValue && remoteValue !== key) {
      const englishBundled = this.lookupDictionary(hisHopeEn, key);
      if (
        this.locale() !== "en" &&
        typeof bundled === "string" &&
        remoteValue === englishBundled
      ) {
        resolved = bundled;
      } else {
        resolved = remoteValue;
      }
    } else if (typeof bundled === "string") {
      resolved = bundled;
    }

    return this.interpolate(resolved, params);
  }

  private lookupDictionary(
    dictionary: HisHopeTranslationDictionary,
    key: string,
  ): string | undefined {
    const value = key
      .split(".")
      .reduce<unknown>(
        (current, part) =>
          current && typeof current === "object"
            ? (current as HisHopeTranslationDictionary)[part]
            : undefined,
        dictionary,
      );
    return typeof value === "string" ? value : undefined;
  }

  /** Locale-aware number formatting (currency, percent, plain) via `Intl`. */
  formatNumber(value: number, options?: Intl.NumberFormatOptions): string {
    return this.numberFormatter(this.locale(), options).format(value);
  }

  /** Locale-aware date/time formatting via `Intl`. */
  formatDate(
    value: Date | number | string,
    options?: Intl.DateTimeFormatOptions,
  ): string {
    const date = value instanceof Date ? value : new Date(value);
    return this.dateTimeFormatter(this.apiLocale(), {
      timeZone: this.timeZone(),
      ...options,
    }).format(date);
  }

  formatCurrency(value: number, currency = this.currency()): string {
    return this.numberFormatter(this.apiLocale(), {
      style: "currency",
      currency,
    }).format(value);
  }

  formatDateTime(
    value: Date | number | string,
    options: Intl.DateTimeFormatOptions = {},
  ): string {
    return this.formatDate(value, {
      dateStyle: "medium",
      timeStyle: "short",
      ...options,
    });
  }

  /** Picks the plural-form key ("one"/"other"/...) via `Intl.PluralRules`, then
   *  translates `${key}.${form}` \u2014 e.g. `t.plural('patients.count', 1)` looks up
   *  `patients.count.one`, falling back to `patients.count.other`. */
  plural(
    key: string,
    count: number,
    params: Record<string, string | number> = {},
  ): string {
    const form = new Intl.PluralRules(this.locale()).select(count);
    const withCount = { count, ...params };
    const specific = this.t(`${key}.${form}`, "");
    if (specific) return this.interpolate(specific, withCount);
    return this.interpolate(this.t(`${key}.other`, key), withCount);
  }

  /**
   * Intl formatters are expensive to construct (tens of microseconds each), so
   * they are cached per locale + options. Time zone is part of the options for
   * date formatters. The cache is cleared on locale changes.
   */
  private numberFormatter(
    locale: string,
    options?: Intl.NumberFormatOptions,
  ): Intl.NumberFormat {
    const key = `n|${locale}|${options ? JSON.stringify(options) : ""}`;
    let formatter = this.formatters.get(key) as Intl.NumberFormat | undefined;
    if (!formatter) {
      formatter = new Intl.NumberFormat(locale, options);
      this.cacheFormatter(key, formatter);
    }
    return formatter;
  }

  private dateTimeFormatter(
    locale: string,
    options: Intl.DateTimeFormatOptions,
  ): Intl.DateTimeFormat {
    const key = `d|${locale}|${JSON.stringify(options)}`;
    let formatter = this.formatters.get(key) as Intl.DateTimeFormat | undefined;
    if (!formatter) {
      formatter = new Intl.DateTimeFormat(locale, options);
      this.cacheFormatter(key, formatter);
    }
    return formatter;
  }

  private cacheFormatter(
    key: string,
    formatter: Intl.NumberFormat | Intl.DateTimeFormat,
  ): void {
    if (this.formatters.size >= HIS_HOPE_FORMATTER_CACHE_LIMIT)
      this.formatters.clear();
    this.formatters.set(key, formatter);
  }

  private bumpVersion(): void {
    this.translationVersion.update((version) => version + 1);
  }

  private interpolate(
    value: string,
    params: Record<string, string | number>,
  ): string {
    return Object.entries(params).reduce(
      (result, [name, replacement]) =>
        result.split(`{{${name}}}`).join(String(replacement)),
      value,
    );
  }

  private applyDocumentLocale(locale: HisHopeLocale): void {
    if (!isPlatformBrowser(this.platformId)) return;
    this.document.documentElement.lang = locale;
    this.document.documentElement.dataset["locale"] = locale;
  }

  private restoreRegionalPreferences(): void {
    if (!isPlatformBrowser(this.platformId)) return;
    const timeZone =
      localStorage.getItem("hh-timezone") ||
      Intl.DateTimeFormat().resolvedOptions().timeZone;
    const currency = localStorage.getItem("hh-currency");
    if (timeZone) this.timeZone.set(timeZone);
    if (currency && /^[A-Z]{3}$/i.test(currency))
      this.currency.set(currency.toUpperCase());
  }
}
