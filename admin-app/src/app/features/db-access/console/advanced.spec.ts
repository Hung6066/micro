import { HttpErrorResponse } from "@angular/common/http";
import { DbAdvisorFinding } from "../../../core/services/db-access-api.service";
import {
  buildCreatePolicy,
  cacheHitPct,
  dropPolicy,
  findingCategory,
  ident,
  missingExtension,
  setFunctionSearchPath,
  setTriggerEnabled,
  sortFindings,
} from "./advanced";

const finding = (rule: string, severity: DbAdvisorFinding["severity"], object = "app.t"): DbAdvisorFinding => ({
  rule,
  severity,
  object,
  message: "m",
});

describe("section 18 helpers", () => {
  it("recognizes a missing extension", () => {
    expect(missingExtension(new HttpErrorResponse({ status: 503, error: { error: "extension_missing", extension: "hypopg" } }))).toBe("hypopg");
    expect(missingExtension(new HttpErrorResponse({ status: 503, error: { error: "gateway_unavailable" } }))).toBeNull();
    expect(missingExtension(new HttpErrorResponse({ status: 400, error: { error: "extension_missing" } }))).toBeNull();
  });

  it("computes the cache hit share", () => {
    expect(cacheHitPct({ shared_blks_hit: 3, shared_blks_read: 1 })).toBe(75);
    expect(cacheHitPct({ shared_blks_hit: 0, shared_blks_read: 0 })).toBeNull();
  });

  it("sorts and filters advisor findings", () => {
    const findings = [
      finding("unused_index", "info"),
      finding("public_grant", "critical"),
      finding("fk_without_index", "warning", "app.b"),
      finding("secret_column_accessible", "warning"),
    ];
    expect(sortFindings(findings, "all").map((f) => f.rule)).toEqual(["public_grant", "fk_without_index", "secret_column_accessible", "unused_index"]);
    expect(sortFindings(findings, "security").map((f) => f.rule)).toEqual(["public_grant", "secret_column_accessible"]);
    expect(sortFindings(findings, "performance").map((f) => f.rule)).toEqual(["fk_without_index", "unused_index"]);
    expect(findingCategory(finding("security_definer_without_search_path", "critical"))).toBe("security");
  });

  it("quotes identifiers in generated DDL", () => {
    expect(ident('we"ird')).toBe('"we""ird"');
    expect(dropPolicy("app", "user", "own rows")).toBe('DROP POLICY "own rows" ON "app"."user";');
    expect(setTriggerEnabled("app", "t", "audit", false)).toBe('ALTER TABLE "app"."t" DISABLE TRIGGER "audit";');
    expect(setFunctionSearchPath("app", "f", "integer")).toBe('ALTER FUNCTION "app"."f"(integer) SET search_path = pg_catalog, "app";');
  });

  it("builds CREATE POLICY within Postgres rules", () => {
    const base = { schema: "app", table: "visits", name: "own", permissive: true, roles: "", using: "doctor_id = current_user_id()", withCheck: "x" };
    expect(buildCreatePolicy({ ...base, command: "SELECT" })).toBe(
      'CREATE POLICY "own" ON "app"."visits"\n  AS PERMISSIVE\n  FOR SELECT\n  TO PUBLIC\n  USING (doctor_id = current_user_id());',
    );
    const insert = buildCreatePolicy({ ...base, command: "INSERT", roles: "app_doctors, current_user" })!;
    expect(insert).toContain('TO "app_doctors", CURRENT_USER');
    expect(insert).not.toContain("USING");
    expect(insert).toContain("WITH CHECK (x)");
    expect(buildCreatePolicy({ ...base, command: "DELETE", using: "" })).toBeNull();
    expect(buildCreatePolicy({ ...base, name: " ", command: "ALL" })).toBeNull();
  });
});
