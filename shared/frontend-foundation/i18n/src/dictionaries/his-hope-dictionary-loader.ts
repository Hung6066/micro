import { HisHopeTranslationDictionary } from "@his-hope/frontend-foundation/contracts";

/**
 * Groups of foundation translation keys. Each group is a lazy chunk per locale,
 * so an app downloads only the groups it registers, and only for the active
 * locale:
 *
 * - `core`: keys every app needs (shared components, errors, auth, tables,
 *   forms, account), including the few `admin.*` and `customerPortal.*` keys
 *   that shared components render.
 * - `admin`: the admin app.
 * - `customerPortal`: the customer portal and the manufacturing operator.
 * - `mobile`: the mobile shells.
 * - `clinical`: the clinical EMR screens (his-hope-app, dashboard-app).
 */
export const HIS_HOPE_I18N_NAMESPACES = [
  "core",
  "admin",
  "customerPortal",
  "mobile",
  "clinical",
] as const;

export type HisHopeI18nNamespace = (typeof HIS_HOPE_I18N_NAMESPACES)[number];

/** Locales with bundled foundation dictionaries. */
export const HIS_HOPE_BUNDLED_LOCALES = ["vi-VN", "en"] as const;

export type HisHopeBundledLocale = (typeof HIS_HOPE_BUNDLED_LOCALES)[number];

type DictionaryModule = { dictionary: HisHopeTranslationDictionary };

// Every import() has a literal path, so ng-packagr emits each one as its own
// chunk next to the i18n FESM file and the app builder turns it into a lazy
// chunk. Do not build these paths dynamically.
const LOADERS: Record<
  HisHopeBundledLocale,
  Record<HisHopeI18nNamespace, () => Promise<DictionaryModule>>
> = {
  "vi-VN": {
    core: () => import("./vi-vn/core"),
    admin: () => import("./vi-vn/admin"),
    customerPortal: () => import("./vi-vn/customer-portal"),
    mobile: () => import("./vi-vn/mobile"),
    clinical: () => import("./vi-vn/clinical"),
  },
  en: {
    core: () => import("./en/core"),
    admin: () => import("./en/admin"),
    customerPortal: () => import("./en/customer-portal"),
    mobile: () => import("./en/mobile"),
    clinical: () => import("./en/clinical"),
  },
};

// Module-level caches: dictionary chunks are immutable, so every service
// instance (and every TestBed) shares them. A resolved entry lets a service
// switch to an already-downloaded locale synchronously.
const resolved = new Map<string, HisHopeTranslationDictionary>();
const pending = new Map<string, Promise<HisHopeTranslationDictionary>>();

function cacheKey(locale: HisHopeBundledLocale, namespace: HisHopeI18nNamespace): string {
  return `${locale}|${namespace}`;
}

export function isHisHopeBundledLocale(locale: string): locale is HisHopeBundledLocale {
  return (HIS_HOPE_BUNDLED_LOCALES as readonly string[]).includes(locale);
}

/** The dictionary group if it has already been downloaded, otherwise `undefined`. */
export function cachedHisHopeDictionary(
  locale: HisHopeBundledLocale,
  namespace: HisHopeI18nNamespace,
): HisHopeTranslationDictionary | undefined {
  return resolved.get(cacheKey(locale, namespace));
}

/** Downloads one dictionary group once; a failed download can be retried. */
export function loadHisHopeDictionary(
  locale: HisHopeBundledLocale,
  namespace: HisHopeI18nNamespace,
): Promise<HisHopeTranslationDictionary> {
  const key = cacheKey(locale, namespace);
  const done = resolved.get(key);
  if (done) return Promise.resolve(done);
  let request = pending.get(key);
  if (!request) {
    request = LOADERS[locale][namespace]().then(
      (module) => {
        resolved.set(key, module.dictionary);
        pending.delete(key);
        return module.dictionary;
      },
      (error: unknown) => {
        pending.delete(key);
        throw error;
      },
    );
    pending.set(key, request);
  }
  return request;
}

/**
 * Downloads dictionary groups ahead of time. After it resolves, services
 * switch to these locales synchronously. Unit tests call it once before all
 * specs so components render translated text without awaiting.
 */
export async function preloadHisHopeDictionaries(
  locales: readonly HisHopeBundledLocale[] = HIS_HOPE_BUNDLED_LOCALES,
  namespaces: readonly HisHopeI18nNamespace[] = HIS_HOPE_I18N_NAMESPACES,
): Promise<void> {
  await Promise.all(
    locales.flatMap((locale) =>
      namespaces.map((namespace) => loadHisHopeDictionary(locale, namespace)),
    ),
  );
}

/** Deep-merges dictionary groups into a new dictionary; the inputs are not mutated. */
export function mergeHisHopeDictionaries(
  parts: readonly HisHopeTranslationDictionary[],
): HisHopeTranslationDictionary {
  const target: HisHopeTranslationDictionary = {};
  for (const part of parts) mergeInto(target, part);
  return target;
}

function mergeInto(
  target: HisHopeTranslationDictionary,
  source: HisHopeTranslationDictionary,
): void {
  for (const [key, value] of Object.entries(source)) {
    if (typeof value === "string") {
      target[key] = value;
      continue;
    }
    const existing = target[key];
    const branch: HisHopeTranslationDictionary =
      existing && typeof existing === "object" ? existing : {};
    target[key] = branch;
    mergeInto(branch, value);
  }
}

/** Test hook: forgets downloaded groups so a spec can exercise the lazy path. Not part of the public API. */
export function resetHisHopeDictionaryCacheForTesting(): void {
  resolved.clear();
  pending.clear();
}
