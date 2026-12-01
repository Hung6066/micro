import { DbJsonScalar, DbRowEdit } from "../../../core/services/db-access-api.service";
import { DbSchemaTable } from "./sql-text";

/**
 * Table editor rules (design 18.2), checked here for the UI and again by the gateway: write/ddl grants only, a real
 * table with a primary key, masked columns never editable, a masked primary key makes the table read-only.
 */
export type RowEditBlock = "level" | "kind" | "no_pk" | "masked_pk" | null;

export function rowEditBlock(table: DbSchemaTable, level: string | undefined): RowEditBlock {
  if (level !== "write" && level !== "ddl") return "level";
  if (table.kind !== "table") return "kind";
  const pk = primaryKey(table);
  if (pk.length === 0) return "no_pk";
  if (pk.some((name) => table.columns.find((c) => c.name === name)?.masked)) return "masked_pk";
  return null;
}

export function primaryKey(table: DbSchemaTable): string[] {
  return table.primary_key?.length ? table.primary_key : table.columns.filter((c) => c.pk).map((c) => c.name);
}

/** Columns a person may type into: not masked. Primary key columns only on insert. */
export function editableColumns(table: DbSchemaTable, op: "insert" | "update"): string[] {
  const pk = new Set(primaryKey(table));
  return table.columns.filter((c) => !c.masked && (op === "insert" || !pk.has(c.name))).map((c) => c.name);
}

/** A cell as text in the editor (null stays null; objects as JSON). */
export function cellText(value: unknown): string | null {
  if (value === null || value === undefined) return null;
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

function scalar(value: unknown): DbJsonScalar {
  if (value === null || value === undefined) return null;
  if (typeof value === "string" || typeof value === "number" || typeof value === "boolean") return value;
  return JSON.stringify(value);
}

/** The full primary key of a result row, or null when a key column is missing from the result. */
export function rowKey(table: DbSchemaTable, columns: string[], row: unknown[]): Record<string, DbJsonScalar> | null {
  const key: Record<string, DbJsonScalar> = {};
  for (const name of primaryKey(table)) {
    const index = columns.indexOf(name);
    if (index < 0 || row[index] === null || row[index] === undefined) return null;
    key[name] = scalar(row[index]);
  }
  return key;
}

/**
 * Builds the gateway request. `draft` holds the text typed per column (null = NULL). For an update only changed,
 * editable columns are sent; Postgres casts the text to each column type.
 */
export function buildRowEdit(
  schema: string,
  table: DbSchemaTable,
  op: "insert" | "update" | "delete",
  original: { columns: string[]; row: unknown[] } | null,
  draft: Record<string, string | null>,
): DbRowEdit | null {
  if (op === "insert") {
    const allowed = new Set(editableColumns(table, "insert"));
    const values: Record<string, DbJsonScalar> = {};
    for (const [name, text] of Object.entries(draft)) if (allowed.has(name) && text !== "") values[name] = text;
    return Object.keys(values).length ? { schema, table: table.name, op, values } : null;
  }
  if (!original) return null;
  const key = rowKey(table, original.columns, original.row);
  if (!key) return null;
  if (op === "delete") return { schema, table: table.name, op, key };
  const allowed = new Set(editableColumns(table, "update"));
  const values: Record<string, DbJsonScalar> = {};
  for (const [name, text] of Object.entries(draft)) {
    if (!allowed.has(name)) continue;
    const index = original.columns.indexOf(name);
    if (index >= 0 && cellText(original.row[index]) === text) continue;
    values[name] = text;
  }
  return Object.keys(values).length ? { schema, table: table.name, op, key, values } : null;
}
