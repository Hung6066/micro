import { EditorState } from "@codemirror/state";
import { CompletionContext, CompletionResult } from "@codemirror/autocomplete";
import { MASKED_NOTE, formatSql, schemaCompletionSource } from "./sql-editor";
import { DbSchema } from "./sql-text";
import { SCHEMA } from "./sql-text.spec";

function complete(doc: string, schema: DbSchema | null = SCHEMA, explicit = false): CompletionResult | null {
  const pos = doc.indexOf("|");
  const text = doc.replace("|", "");
  const state = EditorState.create({ doc: text });
  const result = schemaCompletionSource(() => schema)(new CompletionContext(state, pos, explicit));
  return result instanceof Promise ? null : result;
}

describe("sql-editor completion", () => {
  it("completes an alias with its columns, types and masked marks", () => {
    const result = complete("SELECT c.| FROM customers c")!;
    expect(result.options.map((o) => o.label)).toEqual(["id", "email"]);
    const email = result.options.find((o) => o.label === "email")!;
    expect(email.detail).toContain("text");
    expect(email.detail).toContain(MASKED_NOTE);
    expect(result.from).toBe("SELECT c.".length);
  });

  it("completes a schema with its tables", () => {
    expect(complete("SELECT * FROM audit.|")!.options.map((o) => o.label)).toEqual(["events"]);
  });

  it("still completes tables when Postgres has no row estimate (never analyzed, gateway sends null)", () => {
    const unanalyzed: DbSchema = {
      ...SCHEMA,
      schemas: SCHEMA.schemas.map((s) => ({ ...s, tables: s.tables.map((t) => ({ ...t, row_estimate: null })) })),
    };
    const qualified = complete("SELECT * FROM audit.|", unanalyzed)!;
    expect(qualified.options.map((o) => o.label)).toEqual(["events"]);
    expect(qualified.options[0].detail).not.toContain("rows");
    expect(complete("SELECT * FROM ord|", unanalyzed)!.options.map((o) => o.label)).toContain("orders");
  });

  it("offers the foreign-key join condition after JOIN … ON", () => {
    const result = complete("SELECT * FROM orders o JOIN customers c ON |", SCHEMA, true)!;
    expect(result.options[0].label).toBe("o.customer_id = c.id");
  });

  it("lists tables, columns of the statement and functions for a bare word", () => {
    const labels = complete("SELECT st| FROM orders")!.options.map((o) => o.label);
    expect(labels).toContain("status");
    expect(labels).toContain("customers");
    expect(labels).toContain("audit.events");
    expect(labels).toContain("order_total");
  });

  it("stays quiet without a schema or an unknown qualifier", () => {
    expect(complete("SELECT x.| FROM orders")).toBeNull();
    expect(complete("SELECT c.| FROM customers c", null)).toBeNull();
  });

  it("formats PostgreSQL and leaves unparsable text alone", () => {
    expect(formatSql("select id,status from orders where id=1")).toContain("SELECT\n  id,\n  status\nFROM\n  orders");
    expect(formatSql("select $$ unterminated")).toBe("select $$ unterminated");
  });
});
