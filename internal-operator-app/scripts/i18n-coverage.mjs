// Fails when a translation key used by the operator app has no vi-VN (or en-US) text.
//
// A key "has text" for a locale when the operator dictionaries (src/app/core/i18n/*.ts,
// loaded at bootstrap) or the foundation dictionary groups the app registers (the
// provideHisHopeI18n namespaces in src/app/app.config.ts) define it. Without either,
// the UI shows the English fallback written next to the key, which is what this check prevents
// on the Vietnamese UI.
//
// Usage: node scripts/i18n-coverage.mjs        (exit 1 and a list when keys are missing)
import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const appRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const repoRoot = resolve(appRoot, "..");

const KEY = String.raw`[A-Za-z][\w-]*(?:\.[\w-]+)+`;
const USAGE_PATTERNS = [
  // {{ 'customerPortal.users' | hhTranslate: 'Users' }} and [label]="'x.y' | hhTranslate"
  new RegExp(String.raw`(['"])(${KEY})\1\s*\|\s*hhTranslate\b`, "g"),
  // i18n.t("operator.signature.title", "Electronic signature")
  new RegExp(String.raw`\.t\(\s*(['"])(${KEY})\1`, "g"),
  // navigation and workflow tables: { labelKey: "customerPortal.users", ... }, { key: "x.y", ... }
  new RegExp(String.raw`\b(?:labelKey|key|titleKey|messageKey|fallbackKey)\s*:\s*(['"])(${KEY})\1`, "g"),
];

/** Keys referenced literally in one source file (templates and TypeScript). */
export function extractKeys(source) {
  const keys = new Set();
  for (const pattern of USAGE_PATTERNS) {
    for (const match of source.matchAll(pattern)) keys.add(match[2]);
  }
  // OperatorConfirmService builds operator.confirm.<kind>.{title,message,confirm} from its kind union.
  const kinds = source.match(/export type OperatorConfirmKind\s*=([^;]+);/);
  if (kinds) {
    for (const [, kind] of kinds[1].matchAll(/"([A-Za-z]+)"/g)) {
      for (const part of ["title", "message", "confirm"]) keys.add(`operator.confirm.${kind}.${part}`);
    }
  }
  return keys;
}

/** Flattens a nested foundation dictionary into dotted keys. */
export function flattenDictionary(dictionary, prefix = "", into = new Set()) {
  for (const [name, value] of Object.entries(dictionary ?? {})) {
    const key = prefix ? `${prefix}.${name}` : name;
    if (typeof value === "string") into.add(key);
    else if (value && typeof value === "object") flattenDictionary(value, key, into);
  }
  return into;
}

/** Keys in `used` that neither the app nor the foundation translates for a locale. */
export function findMissing(used, ...available) {
  return [...used].filter((key) => !available.some((set) => set.has(key))).sort();
}

function sourceFiles(directory) {
  const files = [];
  for (const name of readdirSync(directory)) {
    const path = join(directory, name);
    if (statSync(path).isDirectory()) files.push(...sourceFiles(path));
    else if (/\.(ts|html)$/.test(name) && !name.endsWith(".spec.ts")) files.push(path);
  }
  return files;
}

/** Foundation dictionary groups the app registers, read from provideHisHopeI18n({ namespaces }) in app.config.ts. */
export function registeredNamespaces(appConfigSource) {
  const match = appConfigSource.match(/provideHisHopeI18n\(\{[\s\S]*?namespaces:\s*\[([^\]]*)\]/);
  if (!match) throw new Error("app.config.ts: provideHisHopeI18n({ namespaces: [...] }) not found");
  return [...match[1].matchAll(/["']([A-Za-z]+)["']/g)].map(([, name]) => name);
}

/** Group file name: customerPortal -> customer-portal. */
function groupFile(namespace) {
  return namespace.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);
}

/** Loads TypeScript dictionary modules by bundling them with esbuild (an Angular build dependency). */
async function loadTs(entries) {
  const { build } = await import("esbuild");
  const contents = entries.map((path, index) => `export * as m${index} from ${JSON.stringify(path.replaceAll("\\", "/"))};`).join("\n");
  const result = await build({
    stdin: { contents, resolveDir: appRoot, loader: "ts" },
    bundle: true,
    write: false,
    format: "esm",
    platform: "node",
    logLevel: "silent",
  });
  const url = `data:text/javascript;base64,${Buffer.from(result.outputFiles[0].text).toString("base64")}`;
  const module = await import(url);
  return entries.map((_, index) => module[`m${index}`]);
}

export async function checkCoverage() {
  const used = new Set();
  const usedIn = new Map();
  for (const file of sourceFiles(join(appRoot, "src"))) {
    for (const key of extractKeys(readFileSync(file, "utf8"))) {
      used.add(key);
      if (!usedIn.has(key)) usedIn.set(key, relative(appRoot, file).replaceAll("\\", "/"));
    }
  }

  const i18nDirectory = join(appRoot, "src/app/core/i18n");
  const appDictionaryFiles = readdirSync(i18nDirectory).filter((name) => name.endsWith(".ts") && !name.endsWith(".spec.ts")).map((name) => join(i18nDirectory, name));
  const foundationDirectory = join(repoRoot, "shared/frontend-foundation/i18n/src/dictionaries");
  const namespaces = registeredNamespaces(readFileSync(join(appRoot, "src/app/app.config.ts"), "utf8"));
  const groupPaths = (locale) => namespaces.map((namespace) => join(foundationDirectory, locale, `${groupFile(namespace)}.ts`));
  const modules = await loadTs([...groupPaths("en"), ...groupPaths("vi-vn"), ...appDictionaryFiles]);
  const foundationEn = new Set();
  const foundationVi = new Set();
  modules.slice(0, namespaces.length).forEach((module) => flattenDictionary(module.dictionary, "", foundationEn));
  modules.slice(namespaces.length, namespaces.length * 2).forEach((module) => flattenDictionary(module.dictionary, "", foundationVi));
  const appModules = modules.slice(namespaces.length * 2);

  const appKeys = { "vi-VN": new Set(), "en-US": new Set() };
  for (const module of appModules) {
    for (const bundle of Object.values(module)) {
      if (!bundle || typeof bundle !== "object" || Array.isArray(bundle)) continue;
      for (const [locale, translations] of Object.entries(bundle)) {
        const target = appKeys[locale === "en" ? "en-US" : locale];
        if (target) for (const [key, value] of Object.entries(translations)) if (typeof value === "string" && value.trim()) target.add(key);
      }
    }
  }

  return {
    used,
    usedIn,
    missing: {
      "vi-VN": findMissing(used, appKeys["vi-VN"], foundationVi),
      "en-US": findMissing(used, appKeys["en-US"], foundationEn),
    },
  };
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) {
  const { used, usedIn, missing } = await checkCoverage();
  let failed = false;
  for (const [locale, keys] of Object.entries(missing)) {
    if (keys.length === 0) continue;
    failed = true;
    console.error(`${keys.length} translation key(s) without ${locale} text:`);
    for (const key of keys) console.error(`  ${key}  (${usedIn.get(key)})`);
  }
  if (failed) process.exit(1);
  console.log(`i18n coverage: ${used.size} keys used, all translated in vi-VN and en-US.`);
}
