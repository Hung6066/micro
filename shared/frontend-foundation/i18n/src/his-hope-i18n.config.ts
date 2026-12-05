import { InjectionToken } from "@angular/core";
import {
  HisHopeBundledLocale,
  HisHopeI18nNamespace,
} from "./dictionaries/his-hope-dictionary-loader";

/** App translations: locale code (`vi-VN`, `en-US`) → flat `key → text` map. */
export type HisHopeTranslationBundle = Readonly<
  Record<string, Readonly<Record<string, string>>>
>;

/**
 * Lazily loads app-owned translations, usually
 * `() => import("./i18n/app-translations").then((m) => m.appTranslations)`,
 * so they stay out of the initial bundle.
 */
export type HisHopeTranslationsLoader = () => Promise<
  HisHopeTranslationBundle | readonly HisHopeTranslationBundle[]
>;

export interface HisHopeI18nConfig {
  /**
   * Foundation dictionary groups the app renders. Defaults to every group;
   * apps should list only what they use to keep the downloads small.
   */
  readonly namespaces?: readonly HisHopeI18nNamespace[];
  /** App-owned translations, loaded before first render next to the dictionaries. */
  readonly translations?: readonly HisHopeTranslationsLoader[];
  /** Extra locale codes served by a bundled dictionary, e.g. `{ "en-US": "en" }`. */
  readonly localeAliases?: Readonly<Record<string, HisHopeBundledLocale>>;
}

export const HIS_HOPE_I18N_CONFIG = new InjectionToken<HisHopeI18nConfig>(
  "HIS_HOPE_I18N_CONFIG",
);
