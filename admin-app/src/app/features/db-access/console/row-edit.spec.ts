import { DbSchemaTable } from "./sql-text";
import { buildRowEdit, cellText, editableColumns, rowEditBlock, rowKey } from "./row-edit";

const table: DbSchemaTable = {
  name: "patients",
  kind: "table",
  row_estimate: 10,
  primary_key: ["id"],
  foreign_keys: [],
  indexes: [],
  columns: [
    { name: "id", type: "bigint", nullable: false, pk: true, masked: false },
    { name: "name", type: "text", nullable: true, pk: false, masked: false },
    { name: "cccd", type: "text", nullable: true, pk: false, masked: true },
    { name: "meta", type: "jsonb", nullable: true, pk: false, masked: false },
  ],
};

describe("table editor rules (design 18.2)", () => {
  it("allows write and ddl grants on real tables with an unmasked primary key only", () => {
    expect(rowEditBlock(table, "write")).toBeNull();
    expect(rowEditBlock(table, "ddl")).toBeNull();
    expect(rowEditBlock(table, "read")).toBe("level");
    expect(rowEditBlock(table, "read-unmasked")).toBe("level");
    expect(rowEditBlock({ ...table, kind: "view" }, "write")).toBe("kind");
    expect(rowEditBlock({ ...table, primary_key: [], columns: table.columns.map((c) => ({ ...c, pk: false })) }, "write")).toBe("no_pk");
    expect(rowEditBlock({ ...table, columns: table.columns.map((c) => (c.name === "id" ? { ...c, masked: true } : c)) }, "write")).toBe("masked_pk");
  });

  it("never offers masked columns; the key only on insert", () => {
    expect(editableColumns(table, "insert")).toEqual(["id", "name", "meta"]);
    expect(editableColumns(table, "update")).toEqual(["name", "meta"]);
  });

  it("builds an update with the full key and only changed editable columns", () => {
    const original = { columns: ["id", "name", "cccd", "meta"], row: [7, "An", "•••", { a: 1 }] };
    const draft = { id: "8", name: "Bình", cccd: "leak", meta: cellText({ a: 1 }) };
    expect(buildRowEdit("app", table, "update", original, draft)).toEqual({
      schema: "app",
      table: "patients",
      op: "update",
      key: { id: 7 },
      values: { name: "Bình" },
    });
    expect(buildRowEdit("app", table, "update", original, { name: "An" })).toBeNull();
    expect(buildRowEdit("app", table, "update", original, { name: null })?.values).toEqual({ name: null });
  });

  it("builds insert and delete", () => {
    expect(buildRowEdit("app", table, "insert", null, { id: "", name: "Chi", cccd: "x" })).toEqual({
      schema: "app",
      table: "patients",
      op: "insert",
      values: { name: "Chi" },
    });
    expect(buildRowEdit("app", table, "insert", null, { name: "" })).toBeNull();
    expect(buildRowEdit("app", table, "delete", { columns: ["id", "name"], row: [3, "x"] }, {})).toEqual({
      schema: "app",
      table: "patients",
      op: "delete",
      key: { id: 3 },
    });
  });

  it("needs every key column in the result", () => {
    expect(rowKey(table, ["name"], ["x"])).toBeNull();
    expect(rowKey(table, ["id"], [null])).toBeNull();
    expect(buildRowEdit("app", table, "delete", { columns: ["name"], row: ["x"] }, {})).toBeNull();
  });
});
