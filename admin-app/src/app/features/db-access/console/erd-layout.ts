import { DbSchema, DbSchemaTable } from "./sql-text";

/** Box geometry in SVG user units. */
export const ERD_BOX_WIDTH = 220;
export const ERD_HEADER = 26;
export const ERD_ROW = 18;
export const ERD_MAX_ROWS = 12;
export const ERD_GAP_X = 80;
export const ERD_GAP_Y = 40;

export interface ErdBox {
  key: string;
  schema: string;
  table: DbSchemaTable;
  x: number;
  y: number;
  width: number;
  height: number;
  /** Columns drawn in the box (PK and FK columns first), and how many are hidden. */
  shown: DbSchemaTable["columns"];
  hidden: number;
}

export interface ErdEdge {
  from: string;
  to: string;
  label: string;
  path: string;
}

export interface ErdLayout {
  boxes: ErdBox[];
  edges: ErdEdge[];
  width: number;
  height: number;
}

const key = (schema: string, table: string) => `${schema}.${table}`;

/**
 * Lays out the tables of one schema (or the ones matching a filter) on a grid. Connected tables are placed next
 * to each other: breadth-first from the most connected table, then the rest. FK lines go from the FK column's
 * row to the referenced table's header (or the box edge when the column is hidden).
 */
export function layoutErd(schema: DbSchema | null, schemaName: string, filter = ""): ErdLayout {
  const empty: ErdLayout = { boxes: [], edges: [], width: 0, height: 0 };
  const source = schema?.schemas.find((s) => s.name === schemaName);
  if (!source) return empty;
  const q = filter.trim().toLowerCase();
  const tables = source.tables.filter((t) => !q || t.name.toLowerCase().includes(q));
  if (!tables.length) return empty;

  const names = new Set(tables.map((t) => t.name));
  const neighbours = new Map<string, Set<string>>(tables.map((t) => [t.name, new Set<string>()]));
  for (const t of tables)
    for (const fk of t.foreign_keys)
      if (fk.ref_schema === schemaName && names.has(fk.ref_table) && fk.ref_table !== t.name) {
        neighbours.get(t.name)!.add(fk.ref_table);
        neighbours.get(fk.ref_table)!.add(t.name);
      }

  // Breadth-first order from the most connected tables keeps related tables close.
  const order: DbSchemaTable[] = [];
  const seen = new Set<string>();
  const byDegree = [...tables].sort((a, b) => neighbours.get(b.name)!.size - neighbours.get(a.name)!.size || a.name.localeCompare(b.name));
  for (const start of byDegree) {
    if (seen.has(start.name)) continue;
    const queue = [start.name];
    seen.add(start.name);
    while (queue.length) {
      const name = queue.shift()!;
      order.push(tables.find((t) => t.name === name)!);
      for (const next of [...neighbours.get(name)!].sort())
        if (!seen.has(next)) {
          seen.add(next);
          queue.push(next);
        }
    }
  }

  const columns = Math.max(1, Math.ceil(Math.sqrt(order.length)));
  const boxes: ErdBox[] = [];
  const rowHeights: number[] = [];
  order.forEach((table, index) => {
    const fkColumns = new Set(table.foreign_keys.flatMap((fk) => fk.columns));
    const ranked = [...table.columns].sort(
      (a, b) => Number(b.pk) - Number(a.pk) || Number(fkColumns.has(b.name)) - Number(fkColumns.has(a.name)),
    );
    const shown = ranked.slice(0, ERD_MAX_ROWS);
    const height = ERD_HEADER + Math.max(1, shown.length) * ERD_ROW + (ranked.length > shown.length ? ERD_ROW : 0) + 6;
    const row = Math.floor(index / columns);
    rowHeights[row] = Math.max(rowHeights[row] ?? 0, height);
    boxes.push({ key: key(schemaName, table.name), schema: schemaName, table, x: 0, y: 0, width: ERD_BOX_WIDTH, height, shown, hidden: ranked.length - shown.length });
  });
  boxes.forEach((box, index) => {
    const row = Math.floor(index / columns);
    box.x = (index % columns) * (ERD_BOX_WIDTH + ERD_GAP_X) + ERD_GAP_X / 2;
    box.y = rowHeights.slice(0, row).reduce((sum, h) => sum + h + ERD_GAP_Y, ERD_GAP_Y / 2);
  });

  const byKey = new Map(boxes.map((box) => [box.key, box]));
  const edges: ErdEdge[] = [];
  for (const box of boxes) {
    for (const fk of box.table.foreign_keys) {
      const target = byKey.get(key(fk.ref_schema, fk.ref_table));
      if (!target) continue;
      const rowIndex = box.shown.findIndex((c) => c.name === fk.columns[0]);
      const y1 = rowIndex >= 0 ? box.y + ERD_HEADER + rowIndex * ERD_ROW + ERD_ROW / 2 : box.y + ERD_HEADER / 2;
      const y2 = target.y + ERD_HEADER / 2;
      let path: string;
      if (target === box) {
        // Self reference: a loop on the right edge.
        const x = box.x + box.width;
        path = `M ${x} ${y1} C ${x + 40} ${y1}, ${x + 40} ${y2}, ${x} ${y2}`;
      } else {
        const leftToRight = target.x >= box.x;
        const x1 = leftToRight ? box.x + box.width : box.x;
        const x2 = leftToRight ? target.x : target.x + target.width;
        const bend = Math.max(30, Math.abs(x2 - x1) / 2);
        const c1 = leftToRight ? x1 + bend : x1 - bend;
        const c2 = leftToRight ? x2 - bend : x2 + bend;
        path = `M ${x1} ${y1} C ${c1} ${y1}, ${c2} ${y2}, ${x2} ${y2}`;
      }
      edges.push({ from: box.key, to: target.key, label: `${fk.columns.join(", ")} → ${fk.ref_table}(${fk.ref_columns.join(", ")})`, path });
    }
  }
  const width = Math.max(...boxes.map((b) => b.x + b.width)) + ERD_GAP_X / 2 + 40;
  const height = Math.max(...boxes.map((b) => b.y + b.height)) + ERD_GAP_Y / 2;
  return { boxes, edges, width, height };
}
