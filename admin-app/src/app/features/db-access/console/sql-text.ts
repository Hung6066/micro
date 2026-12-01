/**
 * Pure SQL helpers for the console (design section 17). No CodeMirror imports here so they are cheap
 * to unit-test: statement splitting, FROM/JOIN references and aliases, FK join hints, EXPLAIN plan rows.
 */

/** db-access-gateway schema (contract 16.2). */
export interface DbSchemaColumn {
  name: string;
  type: string;
  nullable: boolean;
  default?: string | null;
  pk: boolean;
  masked: boolean;
  mask?: string | null;
}

export interface DbSchemaForeignKey {
  name: string;
  columns: string[];
  ref_schema: string;
  ref_table: string;
  ref_columns: string[];
}

export interface DbSchemaTable {
  name: string;
  kind: "table" | "view" | "matview" | "foreign";
  /** null when Postgres has no estimate yet (table never analyzed). */
  row_estimate: number | null;
  columns: DbSchemaColumn[];
  primary_key: string[];
  foreign_keys: DbSchemaForeignKey[];
  indexes: { name: string; columns: string[]; unique: boolean }[];
}

export interface DbSchema {
  generated_at: string;
  truncated?: boolean;
  schemas: { name: string; tables: DbSchemaTable[] }[];
  functions: { schema: string; name: string; args: string; returns: string }[];
}

export interface Statement {
  from: number;
  to: number;
  text: string;
}

/**
 * Splits on `;` outside quotes, dollar quotes and comments. Positions are offsets in `text`;
 * each statement is trimmed of surrounding whitespace.
 */
export function splitStatements(text: string): Statement[] {
  const result: Statement[] = [];
  let start = 0;
  let i = 0;
  const push = (end: number) => {
    let from = start;
    let to = end;
    while (from < to && /\s/.test(text[from])) from++;
    while (to > from && /\s/.test(text[to - 1])) to--;
    if (to > from) result.push({ from, to, text: text.slice(from, to) });
  };
  while (i < text.length) {
    const ch = text[i];
    const next = text[i + 1];
    if (ch === "-" && next === "-") {
      const end = text.indexOf("\n", i);
      i = end === -1 ? text.length : end + 1;
    } else if (ch === "/" && next === "*") {
      const end = text.indexOf("*/", i + 2);
      i = end === -1 ? text.length : end + 2;
    } else if (ch === "'" || ch === '"') {
      i++;
      while (i < text.length) {
        if (text[i] === ch && text[i + 1] === ch) i += 2;
        else if (text[i] === ch) {
          i++;
          break;
        } else i++;
      }
    } else if (ch === "$") {
      const tag = /^\$[A-Za-z_]?[A-Za-z0-9_]*\$/.exec(text.slice(i));
      if (tag) {
        const end = text.indexOf(tag[0], i + tag[0].length);
        i = end === -1 ? text.length : end + tag[0].length;
      } else i++;
    } else if (ch === ";") {
      push(i);
      start = i + 1;
      i++;
    } else i++;
  }
  push(text.length);
  return result;
}

/**
 * The statement to run for Ctrl/Cmd+Enter: the one containing the cursor, else the nearest one
 * before it (cursor after the `;` or on a blank line), else the first after it.
 */
export function statementAt(text: string, pos: number): Statement | null {
  const statements = splitStatements(text);
  if (!statements.length) return null;
  const inside = statements.find((s) => pos >= s.from && pos <= s.to);
  if (inside) return inside;
  const before = statements.filter((s) => s.to <= pos);
  return before.length ? before[before.length - 1] : statements[0];
}

/** Text with comments and string/identifier quotes blanked out (same length), for simple scanning. */
export function blankLiterals(text: string): string {
  return text
    .replace(/--[^\n]*/g, (m) => " ".repeat(m.length))
    .replace(/\/\*[\s\S]*?\*\//g, (m) => " ".repeat(m.length))
    .replace(/'(?:[^']|'')*'/g, (m) => " ".repeat(m.length));
}

export interface TableRef {
  schema: string | null;
  table: string;
  alias: string | null;
}

const NOT_ALIAS = new Set([
  "on", "using", "where", "join", "left", "right", "inner", "outer", "full", "cross", "natural", "group", "order",
  "limit", "offset", "having", "union", "except", "intersect", "window", "set", "values", "returning", "lateral", "fetch",
  "for", "as",
]);

function unquote(identifier: string): string {
  return identifier.startsWith('"') ? identifier.slice(1, -1).replace(/""/g, '"') : identifier.toLowerCase();
}

/** Tables named after FROM / JOIN / UPDATE / INTO (with schema and alias when given). */
export function tableRefs(sql: string): TableRef[] {
  const text = blankLiterals(sql);
  const ident = String.raw`("(?:[^"]|"")+"|[A-Za-z_][A-Za-z0-9_$]*)`;
  const pattern = new RegExp(
    String.raw`\b(?:from|join|update|into)\s+${ident}(?:\s*\.\s*${ident})?(?:\s+(?:as\s+)?${ident})?`,
    "gi",
  );
  const refs: TableRef[] = [];
  for (const match of text.matchAll(pattern)) {
    const [, first, second, third] = match;
    const schema = second ? unquote(first) : null;
    const table = unquote(second ?? first);
    let alias = third ? unquote(third) : null;
    if (alias && !third!.startsWith('"') && NOT_ALIAS.has(alias)) alias = null;
    refs.push({ schema, table, alias });
  }
  // FROM a, b c : the comma-separated tail of a FROM list.
  const list = new RegExp(String.raw`\bfrom\s+([^;()]*?)(?=\bwhere\b|\bgroup\b|\border\b|\blimit\b|\bjoin\b|$)`, "gis");
  for (const match of text.matchAll(list)) {
    const parts = match[1].split(",").slice(1);
    for (const part of parts) {
      const m = new RegExp(String.raw`^\s*${ident}(?:\s*\.\s*${ident})?(?:\s+(?:as\s+)?${ident})?`, "i").exec(part);
      if (!m) continue;
      const schema = m[2] ? unquote(m[1]) : null;
      const table = unquote(m[2] ?? m[1]);
      const alias = m[3] && !NOT_ALIAS.has(unquote(m[3])) ? unquote(m[3]) : null;
      refs.push({ schema, table, alias });
    }
  }
  return refs;
}

export interface ResolvedTable {
  schema: string;
  table: DbSchemaTable;
}

/** Finds a table by name (and schema, or `public` first, then any schema). */
export function findTable(schema: DbSchema | null, name: string, schemaName: string | null): ResolvedTable | null {
  if (!schema) return null;
  const wanted = name.toLowerCase();
  const candidates = schema.schemas.flatMap((s) =>
    s.tables.filter((t) => t.name.toLowerCase() === wanted).map((t) => ({ schema: s.name, table: t })),
  );
  if (schemaName) return candidates.find((c) => c.schema.toLowerCase() === schemaName.toLowerCase()) ?? null;
  return candidates.find((c) => c.schema === "public") ?? candidates[0] ?? null;
}

/** The table a qualifier (`t` in `t.`) points at: an alias, else a table name, in this statement. */
export function resolveQualifier(schema: DbSchema | null, sql: string, qualifier: string): ResolvedTable | null {
  const q = qualifier.replace(/^"|"$/g, "").toLowerCase();
  const refs = tableRefs(sql);
  const ref = refs.find((r) => r.alias === q) ?? refs.find((r) => !r.alias && r.table === q) ?? refs.find((r) => r.table === q);
  return ref ? findTable(schema, ref.table, ref.schema) : null;
}

const str = (value: unknown): string => (typeof value === "string" ? value : value == null ? "" : String(value));
const strs = (value: unknown): string[] => (Array.isArray(value) ? value.map(str).filter(Boolean) : []);

/**
 * Makes a gateway schema (contract 16.2) safe for the UI: any field the gateway sends as null or leaves out
 * becomes an empty string or list, row_estimate stays null when unknown (never analyzed) and unnamed entries
 * are dropped. Completion, the schema tree, the diagram and the table viewer then never meet a null they
 * would call a method on.
 */
export function normalizeSchema(raw: unknown): DbSchema {
  const root = (raw ?? {}) as Record<string, unknown>;
  const schemas = (Array.isArray(root["schemas"]) ? root["schemas"] : []) as Record<string, unknown>[];
  const functions = (Array.isArray(root["functions"]) ? root["functions"] : []) as Record<string, unknown>[];
  const kinds = ["table", "view", "matview", "foreign"];
  return {
    generated_at: str(root["generated_at"]),
    truncated: root["truncated"] === true,
    schemas: schemas
      .filter((s) => str(s?.["name"]))
      .map((s) => ({
        name: str(s["name"]),
        tables: ((Array.isArray(s["tables"]) ? s["tables"] : []) as Record<string, unknown>[])
          .filter((t) => str(t?.["name"]))
          .map((t) => ({
            name: str(t["name"]),
            kind: (kinds.includes(str(t["kind"])) ? str(t["kind"]) : "table") as DbSchemaTable["kind"],
            row_estimate: typeof t["row_estimate"] === "number" && t["row_estimate"] >= 0 ? (t["row_estimate"] as number) : null,
            columns: ((Array.isArray(t["columns"]) ? t["columns"] : []) as Record<string, unknown>[])
              .filter((c) => str(c?.["name"]))
              .map((c) => ({
                name: str(c["name"]),
                type: str(c["type"]),
                nullable: c["nullable"] !== false,
                default: c["default"] == null ? null : str(c["default"]),
                pk: c["pk"] === true,
                masked: c["masked"] === true,
                mask: c["mask"] == null ? null : str(c["mask"]),
              })),
            primary_key: strs(t["primary_key"]),
            foreign_keys: ((Array.isArray(t["foreign_keys"]) ? t["foreign_keys"] : []) as Record<string, unknown>[])
              .filter((fk) => str(fk?.["ref_table"]) && strs(fk["columns"]).length)
              .map((fk) => ({
                name: str(fk["name"]),
                columns: strs(fk["columns"]),
                ref_schema: str(fk["ref_schema"]) || str(s["name"]),
                ref_table: str(fk["ref_table"]),
                ref_columns: strs(fk["ref_columns"]),
              })),
            indexes: ((Array.isArray(t["indexes"]) ? t["indexes"] : []) as Record<string, unknown>[]).map((index) => ({
              name: str(index?.["name"]),
              columns: strs(index?.["columns"]),
              unique: index?.["unique"] === true,
            })),
          })),
      })),
    functions: functions
      .filter((fn) => str(fn?.["name"]))
      .map((fn) => ({ schema: str(fn["schema"]), name: str(fn["name"]), args: str(fn["args"]), returns: str(fn["returns"]) })),
  };
}

export function quoteIdent(name: string): string {
  return /^[a-z_][a-z0-9_$]*$/.test(name) ? name : `"${name.replace(/"/g, '""')}"`;
}

/**
 * JOIN conditions suggested from foreign keys between the newest table in the statement and the
 * others already there (both directions), written with their aliases.
 */
export function joinHints(schema: DbSchema | null, sql: string): string[] {
  const refs = tableRefs(sql)
    .map((ref) => ({ ref, resolved: findTable(schema, ref.table, ref.schema) }))
    .filter((item): item is { ref: TableRef; resolved: ResolvedTable } => item.resolved !== null);
  if (refs.length < 2) return [];
  const last = refs[refs.length - 1];
  const name = (item: { ref: TableRef }) => quoteIdent(item.ref.alias ?? item.ref.table);
  const hints: string[] = [];
  for (const other of refs.slice(0, -1)) {
    for (const [from, to] of [
      [last, other],
      [other, last],
    ] as const) {
      for (const fk of from.resolved.table.foreign_keys) {
        if (fk.ref_table !== to.resolved.table.name || fk.ref_schema !== to.resolved.schema) continue;
        hints.push(
          fk.columns
            .map((col, i) => `${name(from)}.${quoteIdent(col)} = ${name(to)}.${quoteIdent(fk.ref_columns[i] ?? col)}`)
            .join(" AND "),
        );
      }
    }
  }
  return [...new Set(hints)];
}

/** Maps Postgres' 1-based error position in a statement to an offset in the editor document. */
export function errorOffset(statement: Statement, position: number | null | undefined): number | null {
  if (!position || position < 1) return null;
  return Math.min(statement.from + position - 1, statement.to);
}

export interface PlanRow {
  depth: number;
  node: string;
  relation: string | null;
  totalCost: number | null;
  startupCost: number | null;
  rows: number | null;
  detail: string | null;
  warning: string | null;
}

/** Seq Scan on a table estimated at more than this many rows is highlighted. */
export const SEQ_SCAN_WARN_ROWS = 10_000;

/** Flattens `EXPLAIN (FORMAT JSON)` output into rows for the plan tree. */
export function flattenPlan(plan: unknown, schema: DbSchema | null = null): PlanRow[] {
  const root = Array.isArray(plan) ? (plan[0] as { Plan?: unknown } | undefined)?.Plan : (plan as { Plan?: unknown } | null)?.Plan;
  const rows: PlanRow[] = [];
  const visit = (node: Record<string, unknown>, depth: number) => {
    const relation = (node["Relation Name"] as string | undefined) ?? null;
    const relationSchema = (node["Schema"] as string | undefined) ?? null;
    const planRows = typeof node["Plan Rows"] === "number" ? (node["Plan Rows"] as number) : null;
    const nodeType = String(node["Node Type"] ?? "?");
    let warning: string | null = null;
    if (nodeType === "Seq Scan" && relation) {
      const estimate = findTable(schema, relation, relationSchema)?.table.row_estimate ?? planRows ?? 0;
      if (estimate > SEQ_SCAN_WARN_ROWS) warning = `Seq Scan on ~${estimate.toLocaleString("en-US")} rows`;
    }
    const detail = ["Index Name", "Filter", "Index Cond", "Hash Cond", "Join Filter", "Sort Key"]
      .filter((key) => node[key] !== undefined)
      .map((key) => `${key}: ${Array.isArray(node[key]) ? (node[key] as unknown[]).join(", ") : String(node[key])}`)
      .join(" · ");
    rows.push({
      depth,
      node: nodeType + (node["Join Type"] ? ` (${String(node["Join Type"])})` : ""),
      relation: relation ? (relationSchema ? `${relationSchema}.${relation}` : relation) + (node["Alias"] && node["Alias"] !== relation ? ` ${String(node["Alias"])}` : "") : null,
      totalCost: typeof node["Total Cost"] === "number" ? (node["Total Cost"] as number) : null,
      startupCost: typeof node["Startup Cost"] === "number" ? (node["Startup Cost"] as number) : null,
      rows: planRows,
      detail: detail || null,
      warning,
    });
    for (const child of (node["Plans"] as Record<string, unknown>[] | undefined) ?? []) visit(child, depth + 1);
  };
  if (root && typeof root === "object") visit(root as Record<string, unknown>, 0);
  return rows;
}

/** "mm:ss" (or "h:mm:ss") until the grant ends; "0:00" once past. */
export function formatCountdown(ms: number): string {
  const total = Math.max(0, Math.floor(ms / 1000));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const pad = (n: number) => String(n).padStart(2, "0");
  return h ? `${h}:${pad(m)}:${pad(s)}` : `${m}:${pad(s)}`;
}

/** Cells as TSV for copying (NULL shown as an empty cell, tabs/newlines in values flattened). */
export function toTsv(columns: string[], rows: unknown[][]): string {
  const cell = (value: unknown) =>
    value === null || value === undefined
      ? ""
      : (typeof value === "object" ? JSON.stringify(value) : String(value)).replace(/[\t\r\n]+/g, " ");
  return [columns.map(cell).join("\t"), ...rows.map((row) => row.map(cell).join("\t"))].join("\n");
}
