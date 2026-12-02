import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable, of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { DbQueryResult } from "../../../core/services/db-access-api.service";
import { SCHEMA } from "./sql-text.spec";
import { TableQueryError, VIEWER_MAX_PAGES, buildTableQuery, canFilterColumn, escapeLike, quoteLiteral } from "./table-query";
import { TableViewerComponent } from "./table-viewer.component";
import { layoutErd } from "./erd-layout";
import { filterHistory } from "./query-history.component";

const orders = SCHEMA.schemas[0].tables[0];
const customers = SCHEMA.schemas[0].tables[1];

describe("table viewer query", () => {
  it("quotes literals and escapes LIKE wildcards", () => {
    expect(quoteLiteral("O'Brien")).toBe("'O''Brien'");
    expect(escapeLike("50%_off\\")).toBe("50\\%\\_off\\\\");
    expect(() => quoteLiteral("a\u0000b")).toThrowError(TableQueryError);
  });

  it("builds a bounded SELECT with filters, sort and the primary key as tie-breaker", () => {
    const sql = buildTableQuery({
      schema: "public",
      table: orders,
      filters: [
        { column: "status", op: "eq", value: "paid'; DROP TABLE orders; --" },
        { column: "customer_id", op: "not_null", value: "" },
        { column: "status", op: "contains", value: "10%" },
      ],
      sort: { column: "customer_id", direction: "desc" },
      page: 2,
      maskedLevel: true,
    });
    expect(sql).toBe(
      [
        "SELECT id, customer_id, status FROM public.orders",
        "WHERE status = 'paid''; DROP TABLE orders; --' AND customer_id IS NOT NULL AND status::text ILIKE '%10\\%%'",
        "ORDER BY customer_id DESC NULLS LAST, id",
        "LIMIT 101 OFFSET 200",
      ].join("\n"),
    );
  });

  it("refuses masked columns on masked levels, unknown columns and pages past the limit", () => {
    expect(canFilterColumn(customers, "email", true)).toBeFalse();
    expect(canFilterColumn(customers, "email", false)).toBeTrue();
    const base = { schema: "public", table: customers, filters: [], sort: null, page: 0, maskedLevel: true };
    expect(() => buildTableQuery({ ...base, filters: [{ column: "email", op: "starts", value: "a" }] })).toThrowError(TableQueryError);
    expect(() => buildTableQuery({ ...base, sort: { column: "email", direction: "asc" } })).toThrowError(TableQueryError);
    expect(() => buildTableQuery({ ...base, filters: [{ column: "nope", op: "eq", value: "1" }] })).toThrowError(TableQueryError);
    expect(() => buildTableQuery({ ...base, page: VIEWER_MAX_PAGES })).toThrowError(TableQueryError);
    expect(buildTableQuery({ ...base, maskedLevel: false, filters: [{ column: "email", op: "starts", value: "a" }] })).toContain(
      "email::text ILIKE 'a%'",
    );
  });
});

describe("TableViewerComponent", () => {
  function setup(run: (sql: string) => Observable<DbQueryResult>, maskedLevel = true) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [TableViewerComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: HisHopeI18nService, useValue: { t: (_k: string, f?: string) => f ?? _k, locale: () => "en" } },
      ],
    }).overrideComponent(TableViewerComponent, { set: { template: "" } });
    const viewer = TestBed.createComponent(TableViewerComponent).componentInstance;
    viewer.schemaName = "public";
    viewer.table = customers;
    viewer.maskedLevel = maskedLevel;
    viewer.run = run;
    viewer.ngOnChanges({ table: {} as never });
    return viewer;
  }

  const page = (count: number): DbQueryResult => ({
    columns: ["id", "email"],
    rows: Array.from({ length: count }, (_, i) => [i, "•••"]),
    truncated: false,
    rows_affected: null,
    notice: null,
  });

  it("loads the first page, knows about the next one and pages forward", () => {
    const run = jasmine.createSpy("run").and.returnValues(of(page(101)), of(page(3)));
    const viewer = setup(run);
    expect(run.calls.first().args[0]).toContain("LIMIT 101 OFFSET 0");
    expect(viewer.rows.length).toBe(100);
    expect(viewer.hasNext).toBeTrue();
    expect(viewer.types).toEqual(["bigint", "text"]);
    viewer.load(1);
    expect(run.calls.mostRecent().args[0]).toContain("OFFSET 100");
    expect(viewer.hasNext).toBeFalse();
    expect(viewer.page).toBe(1);
  });

  it("offers only unmasked columns for filters on masked levels and shows statement errors", () => {
    const run = jasmine.createSpy("run").and.returnValues(
      of(page(1)),
      throwError(() => new HttpErrorResponse({ status: 422, error: { error: "statement_error", message: "invalid input syntax for type bigint", sqlstate: "22P02" } })),
    );
    const viewer = setup(run);
    expect(viewer.filterableColumns).toEqual(["id"]);
    expect(viewer.maskedColumns).toEqual(["email"]);
    viewer.draftColumn = "id";
    viewer.draftOp = "eq";
    viewer.draftValue = "abc";
    viewer.addFilter();
    expect(run.calls.mostRecent().args[0]).toContain("WHERE id = 'abc'");
    expect(viewer.error?.sqlstate).toBe("22P02");
  });
});

describe("ERD layout", () => {
  it("places connected tables, draws one edge per foreign key and filters", () => {
    const layout = layoutErd(SCHEMA, "public");
    expect(layout.boxes.map((b) => b.table.name).sort()).toEqual(["customers", "orders"]);
    expect(layout.edges).toEqual([jasmine.objectContaining({ from: "public.orders", to: "public.customers", label: "customer_id → customers(id)" })]);
    expect(layout.edges[0].path).toMatch(/^M [\d.]+ [\d.]+ C /);
    // PK first, then FK columns.
    expect(layout.boxes.find((b) => b.table.name === "orders")!.shown.map((c) => c.name)).toEqual(["id", "customer_id", "status"]);
    expect(layoutErd(SCHEMA, "public", "cust").boxes.length).toBe(1);
    expect(layoutErd(SCHEMA, "public", "cust").edges.length).toBe(0);
    expect(layoutErd(SCHEMA, "missing").boxes).toEqual([]);
    expect(layout.width).toBeGreaterThan(0);
  });
});

describe("query history filter", () => {
  it("searches the normalized text and filters by outcome", () => {
    const base = { grantId: "g", userId: "u", email: null, level: "read", source: "replica" as const, sourceReason: null, statementFingerprint: null,
      statementSha256: "a".repeat(64), rowsReturned: 1, rowsAffected: 0, durationMs: 3, blockReason: null, masked: true, exportSha256: null, time: "" };
    const records = [
      { ...base, id: "1", db: "osdb_a", statementNormalized: "SELECT * FROM orders WHERE id = $1", outcome: "ok" as const },
      { ...base, id: "2", db: "osdb_a", statementNormalized: "DELETE FROM orders", outcome: "blocked" as const },
      { ...base, id: "3", db: "osdb_b", statementNormalized: null, outcome: "ok" as const },
    ];
    expect(filterHistory(records, "orders", "").map((r) => r.id)).toEqual(["1", "2"]);
    expect(filterHistory(records, "", "blocked").map((r) => r.id)).toEqual(["2"]);
    expect(filterHistory(records, "osdb_b", "")).toEqual([]);
  });
});
