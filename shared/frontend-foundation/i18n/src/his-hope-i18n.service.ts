import { DOCUMENT, isPlatformBrowser } from "@angular/common";
import { Inject, Injectable, OnDestroy, Optional, PLATFORM_ID, signal } from "@angular/core";
import { HisHopeTranslationDictionary } from "@his-hope/frontend-foundation/contracts";
import {
  HIS_HOPE_I18N_NAMESPACES,
  HisHopeBundledLocale,
  HisHopeI18nNamespace,
  cachedHisHopeDictionary,
  isHisHopeBundledLocale,
  loadHisHopeDictionary,
  mergeHisHopeDictionaries,
} from "./dictionaries/his-hope-dictionary-loader";
import {
  HIS_HOPE_I18N_CONFIG,
  HisHopeI18nConfig,
  HisHopeTranslationBundle,
} from "./his-hope-i18n.config";

export type HisHopeLocale = string;

/** Upper bound on cached Intl formatters; the cache is cleared when exceeded. */
const HIS_HOPE_FORMATTER_CACHE_LIMIT = 256;

const EMPTY_DICTIONARY: HisHopeTranslationDictionary = Object.freeze({});

/**
 * Translations for the active locale.
 *
 * Foundation dictionaries are split per locale and namespace group and
 * downloaded lazily (see `provideHisHopeI18n`), so only the active locale's
 * groups are fetched. `ready()` resolves once the active locale and the app's
 * own translations are in memory; the `provideHisHopeI18n` initializer awaits
 * it before first render.
 *
 * Lookup order for `t(key)`: server (remote) translations, then app
 * translations, then the foundation dictionary, then the caller's fallback
 * text. There is no English dictionary fallback: the fallback text written
 * next to each key is the English default.
 */
@Injectable({ providedIn: "root" })
export class HisHopeI18nService implements OnDestroy {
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
  private dictionary: HisHopeTranslationDictionary = EMPTY_DICTIONARY;
  private readonly remoteDictionaries: Record<string, Record<string, string>> =
    {};
  private readonly appDictionaries: Record<string, Record<string, string>> = {};
  private readonly document: Document;
  private readonly platformId: object;
  private readonly namespaces: readonly HisHopeI18nNamespace[];
  private readonly localeAliases: Readonly<Record<string, HisHopeBundledLocale>>;
  private readonly formatters = new Map<
    string,
    Intl.NumberFormat | Intl.DateTimeFormat
  >();
  private readonly localeLoads = new Map<string, Promise<boolean>>();
  private localeRequest = 0;
  private localeReady: Promise<void> = Promise.resolve();
  private readonly appTranslationsReady: Promise<void>;
  private syncChannel?: BroadcastChannel;
  private destroyed = false;

  /**
   * Complete dictionaries per locale code. Bundled locales appear here once
   * downloaded; `registerLocale` adds custom ones.
   */
  readonly dictionaries: Record<string, HisHopeTranslationDictionary> = {};

  constructor(
    @Inject(DOCUMENT) document: Document,
    @Inject(PLATFORM_ID) platformId: object,
    @Optional() @Inject(HIS_HOPE_I18N_CONFIG) config?: HisHopeI18nConfig | null,
  ) {
    this.document = document;
    this.platformId = platformId;
    this.namespaces = config?.namespaces?.length
      ? [...new Set(config.namespaces)]
      : HIS_HOPE_I18N_NAMESPACES;
    this.localeAliases = config?.localeAliases ?? {};
    this.appTranslationsReady = this.loadAppTranslations(config?.translations ?? []);
    if (isPlatformBrowser(this.platformId) && "BroadcastChannel" in window) {
      this.syncChannel = new BroadcastChannel("his-hope-preferences");
      this.syncChannel.onmessage = ({ data }) => {
        if (data?.type === "locale" && typeof data.locale === "string")
          void this.setLocale(data.locale, false);
      };
    }
    this.restore();
    this.restoreRegionalPreferences();
  }

  /**
   * Resolves when the active locale's dictionary and the app translations are
   * loaded. Never rejects: a failed download is logged and the UI falls back
   * to the fallback texts.
   */
  ready(): Promise<void> {
    return Promise.all([this.localeReady, this.appTranslationsReady]).then(
      () => undefined,
    );
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.syncChannel?.close();
  }

  /** True when `setLocale(locale)` can switch to this locale. */
  isLocaleAvailable(locale: HisHopeLocale): boolean {
    return !!this.dictionaries[locale] || !!this.bundledLocale(locale);
  }

  /**
   * Downloads a locale's dictionary without switching to it. Resolves `false`
   * for unknown locales and failed downloads.
   */
  loadLocale(locale: HisHopeLocale): Promise<boolean> {
    if (this.dictionaries[locale] || this.assembleCached(locale))
      return Promise.resolve(true);
    const bundled = this.bundledLocale(locale);
    if (!bundled) return Promise.resolve(false);
    let load = this.localeLoads.get(locale);
    if (!load) {
      load = Promise.all(
        this.namespaces.map((namespace) => loadHisHopeDictionary(bundled, namespace)),
      ).then(
        (parts) => {
          this.localeLoads.delete(locale);
          this.dictionaries[locale] ??= mergeHisHopeDictionaries(parts);
          return true;
        },
        (error: unknown) => {
          this.localeLoads.delete(locale);
          console.error(`[HisHopeI18n] Could not load the ${locale} dictionary.`, error);
          return false;
        },
      );
      this.localeLoads.set(locale, load);
    }
    return load;
  }

  /**
   * Switches the active locale. When its dictionary is already in memory the
   * switch is synchronous; otherwise the current texts stay on screen until
   * the dictionary arrives, then the locale and `version` change together.
   * A later call wins over an earlier one that is still loading.
   */
  setLocale(locale: HisHopeLocale, broadcast = true): Promise<void> {
    if (!this.isLocaleAvailable(locale)) return Promise.resolve();
    const request = ++this.localeRequest;
    const loaded = this.dictionaries[locale] ?? this.assembleCached(locale);
    if (loaded) {
      this.applyLocale(locale, loaded, broadcast);
      this.localeReady = Promise.resolve();
      return this.localeReady;
    }
    this.localeReady = this.loadLocale(locale).then((ok) => {
      if (ok && !this.destroyed && request === this.localeRequest)
        this.applyLocale(locale, this.dictionaries[locale], broadcast);
    });
    return this.localeReady;
  }

  /** Server translations; they override app and foundation texts. */
  registerTranslations(
    locale: string,
    translations: Record<string, string>,
  ): void {
    const apiLocale = this.canonicalLocale(locale);
    this.remoteDictionaries[apiLocale] = {
      ...this.remoteDictionaries[apiLocale],
      ...translations,
    };
    // A non-English server value equal to the English text is an untranslated
    // server entry and must not replace the bundled text (see `t`). Deciding
    // that needs the English dictionary, so download it now, off the
    // critical path. Until it arrives the bundled text wins.
    if (
      !this.isEnglish(apiLocale) &&
      Object.keys(translations).length > 0 &&
      !this.englishDictionary()
    ) {
      void this.loadLocale("en").then((ok) => {
        if (ok) this.bumpVersion();
      });
    }
    this.bumpVersion();
  }

  apiLocale(): string {
    return this.canonicalLocale(this.locale());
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

  /** Registers a complete dictionary for a custom locale code. */
  registerLocale(
    locale: HisHopeLocale,
    dictionary: HisHopeTranslationDictionary,
  ): void {
    this.dictionaries[locale] = dictionary;
    this.bumpVersion();
  }

  restore(): void {
    let locale: HisHopeLocale = "vi-VN";
    if (isPlatformBrowser(this.platformId)) {
      const stored = localStorage.getItem("hh-locale");
      const documentLocale = this.document.documentElement.lang;
      locale =
        stored && this.isLocaleAvailable(stored)
          ? stored
          : documentLocale.toLowerCase().startsWith("en")
            ? "en"
            : "vi-VN";
    }
    const loaded = this.dictionaries[locale] ?? this.assembleCached(locale);
    if (!loaded) {
      // First load: adopt the locale now (document language, formatters) and
      // fill in the texts when the dictionary arrives. `ready()` covers this.
      this.locale.set(locale);
      this.applyDocumentLocale(locale);
    }
    void this.setLocale(locale, false);
  }

  configure(locale: string, dictionary?: HisHopeTranslationDictionary): void {
    if (dictionary) {
      this.localeRequest++;
      this.locale.set(locale as HisHopeLocale);
      this.dictionary = dictionary;
      this.formatters.clear();
      this.bumpVersion();
      this.applyDocumentLocale(locale);
      return;
    }
    void this.setLocale(locale);
  }

  t(
    key: string,
    fallback = key,
    params: Record<string, string | number> = {},
  ): string {
    this.translationVersion();
    const apiLocale = this.apiLocale();
    const bundled =
      this.appDictionaries[apiLocale]?.[key] ??
      this.lookupDictionary(this.dictionary, key);
    const remoteValue = this.remoteDictionaries[apiLocale]?.[key];
    let resolved = fallback;

    if (remoteValue && remoteValue !== key) {
      resolved =
        typeof bundled === "string" &&
        !this.isEnglish(this.locale()) &&
        this.echoesEnglish(key, remoteValue)
          ? bundled
          : remoteValue;
    } else if (typeof bundled === "string") {
      resolved = bundled;
    }

    return this.interpolate(resolved, params);
  }

  /**
   * True when a server value for a non-English locale is just the English
   * text, i.e. the server has no translation for it. While the English
   * dictionary is still downloading the answer is "yes", so bundled text is
   * kept rather than flashing English.
   */
  private echoesEnglish(key: string, remoteValue: string): boolean {
    const appEnglish = this.appDictionaries["en-US"]?.[key];
    if (appEnglish !== undefined) return remoteValue === appEnglish;
    const english = this.englishDictionary();
    if (!english) return true;
    return remoteValue === this.lookupDictionary(english, key);
  }

  private englishDictionary(): HisHopeTranslationDictionary | undefined {
    return this.dictionaries["en"] ?? this.assembleCached("en");
  }

  private isEnglish(locale: string): boolean {
    return this.bundledLocale(locale) === "en" || locale === "en-US";
  }

  private canonicalLocale(locale: string): string {
    return locale === "en" ? "en-US" : locale;
  }

  private bundledLocale(locale: HisHopeLocale): HisHopeBundledLocale | undefined {
    if (isHisHopeBundledLocale(locale)) return locale;
    return this.localeAliases[locale];
  }

  /** Builds a locale's dictionary from already-downloaded groups, if all are present. */
  private assembleCached(
    locale: HisHopeLocale,
  ): HisHopeTranslationDictionary | undefined {
    const bundled = this.bundledLocale(locale);
    if (!bundled) return undefined;
    const parts: HisHopeTranslationDictionary[] = [];
    for (const namespace of this.namespaces) {
      const part = cachedHisHopeDictionary(bundled, namespace);
      if (!part) return undefined;
      parts.push(part);
    }
    return (this.dictionaries[locale] = mergeHisHopeDictionaries(parts));
  }

  private applyLocale(
    locale: HisHopeLocale,
    dictionary: HisHopeTranslationDictionary,
    broadcast: boolean,
  ): void {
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

  private loadAppTranslations(
    loaders: readonly (() => Promise<
      HisHopeTranslationBundle | readonly HisHopeTranslationBundle[]
    >)[],
  ): Promise<void> {
    if (!loaders.length) return Promise.resolve();
    return Promise.all(
      loaders.map((load) =>
        load().then(
          (result) => {
            const bundles = Array.isArray(result) ? result : [result];
            for (const bundle of bundles as HisHopeTranslationBundle[])
              this.registerAppTranslations(bundle);
          },
          (error: unknown) =>
            console.error("[HisHopeI18n] Could not load app translations.", error),
        ),
      ),
    ).then(() => this.bumpVersion());
  }

  private registerAppTranslations(bundle: HisHopeTranslationBundle): void {
    for (const [locale, translations] of Object.entries(bundle)) {
      const apiLocale = this.canonicalLocale(locale);
      this.appDictionaries[apiLocale] = {
        ...this.appDictionaries[apiLocale],
        ...translations,
      };
    }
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
