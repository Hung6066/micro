import assert from "node:assert/strict";
import { test } from "node:test";
import { checkCoverage, extractKeys, findMissing, flattenDictionary, registeredNamespaces } from "./i18n-coverage.mjs";

test("extracts keys from pipes, i18n.t calls and label tables", () => {
  const keys = extractKeys(`
    {{ 'customerPortal.users' | hhTranslate: 'Users' }}
    [label]="'common.remove' | hhTranslate: 'Remove'"
    this.i18n.t("operator.signature.title", "Electronic signature");
    { id: "catalog", labelKey: "buyer.nav.catalog", fallback: "Catalog & pricing" }
    { key: "status", label: "Status" }
    this.i18n.t(\`operator.confirm.\${kind}.title\`, text.title);
  `);
  assert.deepEqual([...keys].sort(), ["buyer.nav.catalog", "common.remove", "customerPortal.users", "operator.signature.title"]);
});

test("expands OperatorConfirmKind into its three dialog keys", () => {
  const keys = extractKeys(`export type OperatorConfirmKind =\n  | "closeCapa"\n  | "approveRecipe";`);
  assert.ok(keys.has("operator.confirm.closeCapa.title"));
  assert.ok(keys.has("operator.confirm.closeCapa.message"));
  assert.ok(keys.has("operator.confirm.approveRecipe.confirm"));
  assert.equal(keys.size, 6);
});

test("a key is covered by the app dictionary or the nested foundation dictionary", () => {
  const foundation = flattenDictionary({ locale: "vi-VN", common: { save: "Lưu" } });
  const app = new Set(["customerPortal.workspace"]);
  const used = new Set(["common.save", "customerPortal.workspace", "common.active"]);
  assert.deepEqual(findMissing(used, app, foundation), ["common.active"]);
});

test("every key the operator app uses has vi-VN and en-US text", async () => {
  const { used, missing } = await checkCoverage();
  assert.ok(used.size > 100, `only ${used.size} keys found: the extraction patterns no longer match the templates`);
  assert.deepEqual(missing["vi-VN"], []);
  assert.deepEqual(missing["en-US"], []);
});

test("reads the registered foundation groups from provideHisHopeI18n in app.config.ts", () => {
  const source = `provideHisHopeI18n({\n  namespaces: ["core", 'customerPortal'],\n  translations: [],\n})`;
  assert.deepEqual(registeredNamespaces(source), ["core", "customerPortal"]);
  assert.throws(() => registeredNamespaces("export const appConfig = {};"));
});
