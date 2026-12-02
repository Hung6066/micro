import { HttpErrorResponse } from "@angular/common/http";
import { DbAdvisorFinding, DbStatementStat } from "../../../core/services/db-access-api.service";

/**
 * Pure helpers for the section 18 views (performance, advisor, index advisor, object management). The DDL builder
 * only writes SQL text into an editor tab; nothing here runs a statement.
 */

/** Always-quoted identifier (DDL is generated, so reserved words and case are kept safe). */
export function ident(name: string): string {
  return `"${name.replace(/"/g, '""')}"`;
}

export function qualified(schema: string, name: string): string {
  return `${ident(schema)}.${ident(name)}`;
}

/** The extension a 503 extension_missing names (pg_stat_statements, hypopg), or null for any other error. */
export function missingExtension(error: HttpErrorResponse): string | null {
  const body = error.error as { error?: string; extension?: string } | null;
  return error.status === 503 && body?.error === "extension_missing" ? (body.extension ?? "?") : null;
}

/** Share of blocks served from the buffer cache, in percent (null when no blocks were touched). */
export function cacheHitPct(stat: Pick<DbStatementStat, "shared_blks_hit" | "shared_blks_read">): number | null {
  const total = stat.shared_blks_hit + stat.shared_blks_read;
  return total > 0 ? Math.round((stat.shared_blks_hit / total) * 1000) / 10 : null;
}

const SECURITY_RULES = new Set(["secret_column_accessible", "tenant_table_without_rls", "security_definer_without_search_path", "public_grant"]);
const SEVERITY_ORDER: Record<string, number> = { critical: 0, warning: 1, info: 2 };

export type AdvisorCategory = "all" | "performance" | "security";

export function findingCategory(finding: DbAdvisorFinding): Exclude<AdvisorCategory, "all"> {
  return SECURITY_RULES.has(finding.rule) ? "security" : "performance";
}

/** Findings of a category, most severe first, then by object name. */
export function sortFindings(findings: DbAdvisorFinding[], category: AdvisorCategory): DbAdvisorFinding[] {
  return findings
    .filter((finding) => category === "all" || findingCategory(finding) === category)
    .sort(
      (a, b) =>
        (SEVERITY_ORDER[a.severity] ?? 9) - (SEVERITY_ORDER[b.severity] ?? 9) ||
        a.rule.localeCompare(b.rule) ||
        a.object.localeCompare(b.object),
    );
}

// ── DDL builder (18.8, ddl grants) ──────────────────────────────────────────

export interface PolicyDraft {
  schema: string;
  table: string;
  name: string;
  command: "ALL" | "SELECT" | "INSERT" | "UPDATE" | "DELETE";
  permissive: boolean;
  roles: string;
  using: string;
  withCheck: string;
}

export const POLICY_COMMANDS: PolicyDraft["command"][] = ["ALL", "SELECT", "INSERT", "UPDATE", "DELETE"];

/** Role list as typed ("a, b"); PUBLIC and CURRENT_USER stay keywords. */
function roleList(text: string): string {
  const roles = text
    .split(",")
    .map((role) => role.trim())
    .filter(Boolean)
    .map((role) => (/^(public|current_user|session_user|current_role)$/i.test(role) ? role.toUpperCase() : ident(role)));
  return roles.length ? roles.join(", ") : "PUBLIC";
}

/**
 * CREATE POLICY text. USING is not allowed for INSERT and WITH CHECK is not allowed for SELECT/DELETE (Postgres
 * rules), so those parts are left out. Returns null until schema, table, name and a condition are set.
 */
export function buildCreatePolicy(draft: PolicyDraft): string | null {
  const using = draft.command === "INSERT" ? "" : draft.using.trim();
  const check = draft.command === "SELECT" || draft.command === "DELETE" ? "" : draft.withCheck.trim();
  if (!draft.schema.trim() || !draft.table.trim() || !draft.name.trim() || (!using && !check)) return null;
  const lines = [
    `CREATE POLICY ${ident(draft.name.trim())} ON ${qualified(draft.schema.trim(), draft.table.trim())}`,
    `  AS ${draft.permissive ? "PERMISSIVE" : "RESTRICTIVE"}`,
    `  FOR ${draft.command}`,
    `  TO ${roleList(draft.roles)}`,
  ];
  if (using) lines.push(`  USING (${using})`);
  if (check) lines.push(`  WITH CHECK (${check})`);
  return lines.join("\n") + ";";
}

export function dropPolicy(schema: string, table: string, name: string): string {
  return `DROP POLICY ${ident(name)} ON ${qualified(schema, table)};`;
}

export function setRowLevelSecurity(schema: string, table: string, enable: boolean): string {
  return `ALTER TABLE ${qualified(schema, table)} ${enable ? "ENABLE" : "DISABLE"} ROW LEVEL SECURITY;`;
}

export function setTriggerEnabled(schema: string, table: string, trigger: string, enable: boolean): string {
  return `ALTER TABLE ${qualified(schema, table)} ${enable ? "ENABLE" : "DISABLE"} TRIGGER ${ident(trigger)};`;
}

export function setFunctionSearchPath(schema: string, name: string, args: string): string {
  return `ALTER FUNCTION ${qualified(schema, name)}(${args}) SET search_path = pg_catalog, ${ident(schema)};`;
}
