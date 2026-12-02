import { DbSchemaTable, quoteIdent } from "./sql-text";

/** Table viewer paging (bounded): 100 rows a page, at most 50 pages. */
export const VIEWER_PAGE_SIZE = 100;
export const VIEWER_MAX_PAGES = 50;

export type FilterOp = "eq" | "neq" | "gt" | "gte" | "lt" | "lte" | "contains" | "starts" | "is_null" | "not_null";

export const FILTER_OPS: readonly { op: FilterOp; label: string; needsValue: boolean }[] = [
  { op: "eq", label: "=", needsValue: true },
  { op: "neq", label: "≠", needsValue: true },
  { op: "gt", label: ">", needsValue: true },
  { op: "gte", label: "≥", needsValue: true },
  { op: "lt", label: "<", needsValue: true },
  { op: "lte", label: "≤", needsValue: true },
  { op: "contains", label: "contains", needsValue: true },
  { op: "starts", label: "starts with", needsValue: true },
  { op: "is_null", label: "is NULL", needsValue: false },
  { op: "not_null", label: "is not NULL", needsValue: false },
];

export interface ColumnFilter {
  column: string;
  op: FilterOp;
  value: string;
}

export interface TableQuery {
  schema: string;
  table: DbSchemaTable;
  filters: ColumnFilter[];
  sort: { column: string; direction: "asc" | "desc" } | null;
  page: number;
  /** Masked levels: filters and sorting on masked columns are refused (they would reveal the value). */
  maskedLevel: boolean;
}

export class TableQueryError extends Error {}

/** Standard SQL string literal (standard_conforming_strings=on): quotes doubled; NUL refused. */
export function quoteLiteral(value: string): string {
  if (value.includes("\u0000")) throw new TableQueryError("Values cannot contain a NUL character.");
  return `'${value.replace(/'/g, "''")}'`;
}

/** Escapes LIKE wildcards with the default backslash escape. */
export function escapeLike(value: string): string {
  return value.replace(/[\\%_]/g, (ch) => `\\${ch}`);
}

/** Whether filtering or sorting on this column is allowed at the grant's level. */
export function canFilterColumn(table: DbSchemaTable, column: string, maskedLevel: boolean): boolean {
  const meta = table.columns.find((c) => c.name === column);
  return !!meta && !(maskedLevel && meta.masked);
}

function condition(filter: ColumnFilter): string {
  const col = quoteIdent(filter.column);
  switch (filter.op) {
    case "eq":
      return `${col} = ${quoteLiteral(filter.value)}`;
    case "neq":
      return `${col} <> ${quoteLiteral(filter.value)}`;
    case "gt":
      return `${col} > ${quoteLiteral(filter.value)}`;
    case "gte":
      return `${col} >= ${quoteLiteral(filter.value)}`;
    case "lt":
      return `${col} < ${quoteLiteral(filter.value)}`;
    case "lte":
      return `${col} <= ${quoteLiteral(filter.value)}`;
    case "contains":
      return `${col}::text ILIKE ${quoteLiteral(`%${escapeLike(filter.value)}%`)}`;
    case "starts":
      return `${col}::text ILIKE ${quoteLiteral(`${escapeLike(filter.value)}%`)}`;
    case "is_null":
      return `${col} IS NULL`;
    case "not_null":
      return `${col} IS NOT NULL`;
  }
}

/**
 * The SELECT the viewer sends through the normal query call (the gateway checks, limits, masks and audits it).
 * Identifiers come from the schema and are quoted; only known columns and operators are accepted.
 */
export function buildTableQuery(query: TableQuery): string {
  const page = Math.trunc(query.page);
  if (page < 0 || page >= VIEWER_MAX_PAGES) throw new TableQueryError(`Pages go from 1 to ${VIEWER_MAX_PAGES}.`);
  const where: string[] = [];
  for (const filter of query.filters) {
    if (!canFilterColumn(query.table, filter.column, query.maskedLevel))
      throw new TableQueryError(`Column "${filter.column}" cannot be filtered at this level.`);
    if (!FILTER_OPS.some((item) => item.op === filter.op)) throw new TableQueryError("Unknown filter.");
    where.push(condition(filter));
  }
  if (query.sort && !canFilterColumn(query.table, query.sort.column, query.maskedLevel))
    throw new TableQueryError(`Column "${query.sort.column}" cannot be sorted at this level.`);
  const from = `${quoteIdent(query.schema)}.${quoteIdent(query.table.name)}`;
  // A stable order makes pages consistent: the chosen column, then the primary key.
  const order = [
    ...(query.sort ? [`${quoteIdent(query.sort.column)} ${query.sort.direction === "desc" ? "DESC" : "ASC"} NULLS LAST`] : []),
    ...query.table.primary_key.filter((col) => col !== query.sort?.column).map((col) => quoteIdent(col)),
  ];
  // The schema lists only the columns the grant may read (has_column_privilege), so naming them keeps tables
  // with secret columns (no SELECT on those, section 19) viewable; SELECT * would fail on them.
  const columns = query.table.columns.length ? query.table.columns.map((c) => quoteIdent(c.name)).join(", ") : "*";
  return [
    `SELECT ${columns} FROM ${from}`,
    where.length ? `WHERE ${where.join(" AND ")}` : null,
    order.length ? `ORDER BY ${order.join(", ")}` : null,
    `LIMIT ${VIEWER_PAGE_SIZE + 1} OFFSET ${page * VIEWER_PAGE_SIZE}`,
  ]
    .filter(Boolean)
    .join("\n");
}
