import {
  DbSchema,
  errorOffset,
  flattenPlan,
  formatCountdown,
  joinHints,
  normalizeSchema,
  resolveQualifier,
  splitStatements,
  statementAt,
  tableRefs,
  toTsv,
} from "./sql-text";

export const SCHEMA: DbSchema = {
  generated_at: "2026-12-01T00:00:00Z",
  schemas: [
    {
      name: "public",
      tables: [
        {
          name: "orders",
          kind: "table",
          row_estimate: 250_000,
          columns: [
            { name: "id", type: "bigint", nullable: false, pk: true, masked: false },
            { name: "customer_id", type: "bigint", nullable: false, pk: false, masked: false },
            { name: "status", type: "text", nullable: false, pk: false, masked: false },
          ],
          primary_key: ["id"],
          foreign_keys: [
            { name: "fk_orders_customer", columns: ["customer_id"], ref_schema: "public", ref_table: "customers", ref_columns: ["id"] },
          ],
          indexes: [{ name: "ix_orders_customer", columns: ["customer_id"], unique: false }],
        },
        {
          name: "customers",
          kind: "table",
          row_estimate: 900,
          columns: [
            { name: "id", type: "bigint", nullable: false, pk: true, masked: false },
            { name: "email", type: "text", nullable: false, pk: false, masked: true, mask: "partial" },
          ],
          primary_key: ["id"],
          foreign_keys: [],
          indexes: [],
        },
      ],
    },
    { name: "audit", tables: [{ name: "events", kind: "view", row_estimate: 10, columns: [], primary_key: [], foreign_keys: [], indexes: [] }] },
  ],
  functions: [{ schema: "public", name: "order_total", args: "bigint", returns: "numeric" }],
};

describe("sql-text", () => {
  it("splits statements outside quotes, dollar quotes and comments", () => {
    const text = "SELECT ';' AS a; -- one; two\nSELECT $$x;y$$; /* ; */ SELECT \"a;b\" FROM t";
    const parts = splitStatements(text).map((s) => s.text);
    expect(parts).toEqual(["SELECT ';' AS a", "-- one; two\nSELECT $$x;y$$", "/* ; */ SELECT \"a;b\" FROM t"]);
  });

  it("picks the statement at the cursor, else the one before it", () => {
    const text = "SELECT 1;\n\nSELECT 2;\n";
    expect(statementAt(text, 3)?.text).toBe("SELECT 1");
    expect(statementAt(text, 14)?.text).toBe("SELECT 2");
    expect(statementAt(text, text.length)?.text).toBe("SELECT 2");
    expect(statementAt("   ", 1)).toBeNull();
  });

  it("finds tables with schema and alias after FROM, JOIN and comma lists", () => {
    const refs = tableRefs('SELECT o.id FROM public.orders o, audit."events" e JOIN customers AS c ON true WHERE o.id = 1');
    expect(refs).toEqual(
      jasmine.arrayContaining([
        { schema: "public", table: "orders", alias: "o" },
        { schema: null, table: "customers", alias: "c" },
        { schema: "audit", table: "events", alias: "e" },
      ]),
    );
    expect(tableRefs("SELECT * FROM orders WHERE id = 1")).toEqual([{ schema: null, table: "orders", alias: null }]);
  });

  it("resolves an alias or a table name to its columns", () => {
    expect(resolveQualifier(SCHEMA, "SELECT c. FROM customers c", "c")?.table.name).toBe("customers");
    expect(resolveQualifier(SCHEMA, "SELECT orders. FROM orders", "orders")?.table.name).toBe("orders");
    expect(resolveQualifier(SCHEMA, "SELECT x. FROM orders", "x")).toBeNull();
  });

  it("suggests join conditions from foreign keys in both directions", () => {
    expect(joinHints(SCHEMA, "SELECT * FROM orders o JOIN customers c ON ")).toEqual(["o.customer_id = c.id"]);
    expect(joinHints(SCHEMA, "SELECT * FROM customers c JOIN orders o ON ")).toEqual(["o.customer_id = c.id"]);
    expect(joinHints(SCHEMA, "SELECT * FROM orders")).toEqual([]);
  });

  it("maps a 1-based Postgres error position into the document", () => {
    const statement = { from: 10, to: 30, text: "SELECT nme FROM t" };
    expect(errorOffset(statement, 8)).toBe(17);
    expect(errorOffset(statement, undefined)).toBeNull();
    expect(errorOffset(statement, 500)).toBe(30);
  });

  it("flattens an EXPLAIN plan and flags Seq Scans on large tables", () => {
    const plan = [
      {
        Plan: {
          "Node Type": "Hash Join",
          "Join Type": "Inner",
          "Startup Cost": 1.5,
          "Total Cost": 900.25,
          "Plan Rows": 100,
          "Hash Cond": "(o.customer_id = c.id)",
          Plans: [
            { "Node Type": "Seq Scan", "Relation Name": "orders", Schema: "public", Alias: "o", "Total Cost": 800, "Plan Rows": 250000 },
            { "Node Type": "Seq Scan", "Relation Name": "customers", Schema: "public", Alias: "c", "Total Cost": 20, "Plan Rows": 900 },
          ],
        },
      },
    ];
    const rows = flattenPlan(plan, SCHEMA);
    expect(rows.map((r) => [r.depth, r.node])).toEqual([
      [0, "Hash Join (Inner)"],
      [1, "Seq Scan"],
      [1, "Seq Scan"],
    ]);
    expect(rows[0].detail).toContain("Hash Cond");
    expect(rows[1].warning).toContain("250,000");
    expect(rows[2].warning).toBeNull();
    expect(rows[1].relation).toBe("public.orders o");
    expect(flattenPlan(null)).toEqual([]);
  });

  it("formats the countdown and TSV", () => {
    expect(formatCountdown(65_000)).toBe("1:05");
    expect(formatCountdown(3_725_000)).toBe("1:02:05");
    expect(formatCountdown(-5)).toBe("0:00");
    expect(toTsv(["a", "b"], [[1, null], ["x\ty", { k: 1 }]])).toBe('a\tb\n1\t\nx y\t{"k":1}');
  });

  it("normalizes null and missing schema fields from the gateway", () => {
    const schema = normalizeSchema({
      generated_at: null,
      schemas: [
        {
          name: "public",
          tables: [
            {
              name: "events",
              kind: null,
              row_estimate: -1,
              columns: [{ name: "id", type: null, nullable: null, pk: true, masked: null, mask: null }, { name: null }],
              primary_key: null,
              foreign_keys: [{ name: "fk", columns: ["user_id"], ref_schema: null, ref_table: "users", ref_columns: null }, { ref_table: null }],
              indexes: null,
            },
            { name: null },
          ],
        },
        { name: null, tables: [] },
      ],
      functions: [{ schema: "public", name: "f", args: null, returns: null }, { name: null }],
    });
    const table = schema.schemas[0].tables[0];
    expect(schema.schemas.length).toBe(1);
    expect(schema.schemas[0].tables.length).toBe(1);
    expect(table.kind).toBe("table");
    expect(table.row_estimate).toBeNull();
    expect(table.columns).toEqual([{ name: "id", type: "", nullable: true, default: null, pk: true, masked: false, mask: null }]);
    expect(table.primary_key).toEqual([]);
    expect(table.indexes).toEqual([]);
    expect(table.foreign_keys).toEqual([{ name: "fk", columns: ["user_id"], ref_schema: "public", ref_table: "users", ref_columns: [] }]);
    expect(schema.functions).toEqual([{ schema: "public", name: "f", args: "", returns: "" }]);
    expect(normalizeSchema(null).schemas).toEqual([]);
  });
});
