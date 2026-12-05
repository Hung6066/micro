import {
  EnvironmentProviders,
  inject,
  makeEnvironmentProviders,
  provideAppInitializer,
} from "@angular/core";
import { HIS_HOPE_I18N_CONFIG, HisHopeI18nConfig } from "./his-hope-i18n.config";
import { HisHopeI18nService } from "./his-hope-i18n.service";

/**
 * Configures the foundation translations for an app: which dictionary groups
 * it renders, its own lazily loaded translations and locale aliases. The app
 * initializer waits for the active locale's dictionary, so the first render
 * never shows raw keys or fallback texts.
 *
 * ```ts
 * provideHisHopeI18n({
 *   namespaces: ["core", "admin"],
 *   translations: [() => import("./i18n/app-translations").then((m) => m.appTranslations)],
 * })
 * ```
 */
export function provideHisHopeI18n(
  config: HisHopeI18nConfig = {},
): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: HIS_HOPE_I18N_CONFIG, useValue: config },
    provideAppInitializer(() => inject(HisHopeI18nService).ready()),
  ]);
}
