import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HttpErrorResponse } from "@angular/common/http";
import { ActivatedRoute, convertToParamMap } from "@angular/router";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  DbAccessApiService,
  DbAccessGrant,
  DbQueryResult,
} from "../../core/services/db-access-api.service";
import { SqlConsolePageComponent, formatCell, nextOffset } from "./sql-console-page.component";
import { sortSnippets } from "../../core/services/db-access-api.service";
import { SCHEMA } from "./console/sql-text.spec";

function grant(overrides: Partial<DbAccessGrant> = {}): DbAccessGrant {
  return {
    id: "g-1",
    databaseId: "db-1",
    db: "osdb_bf422962c66fb81ed15531d03a46af77",
    dataClass: "sensitive",
    level: "read",
    export: false,
    reason: "Investigate duplicate leads",
    ticketRef: null,
    durationMinutes: 60,
    requiredApprovals: 1,
    requiresPasskey: false,
    breakGlass: false,
    approverGroupKey: "openship-db-approvers",
    status: "active",
    requestedBy: "u-1",
    requestedByEmail: "a@example.test",
    requestedAt: "2026-11-30T01:00:00Z",
    pendingUntil: "2026-11-30T02:00:00Z",
    activatedAt: new Date(Date.now() - 60_000).toISOString(),
    expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
    closedByEmail: null,
    closedAt: null,
    closeReason: null,
    approvals: [],
    requestedByMe: true,
    canDecide: false,
    remainingMinutes: 30,
    ...overrides,
  };
}

const result: DbQueryResult = { columns: ["id", "email"], rows: [[1, "•••"]], truncated: false, rows_affected: null, notice: null };

function setup(api: Partial<DbAccessApiService>, g: Partial<DbAccessGrant> = {}) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [SqlConsolePageComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: DbAccessApiService,
        useValue: {
          catalog: () =>
            of({
              enabled: true, exportEnabled: true, isApprover: false, isSuperAdmin: false, isReader: false,
              databases: [{ id: "db-1", name: "osdb_bf422962c66fb81ed15531d03a46af77", displayName: "ContentService", service: null,
                dataClass: "sensitive", approverGroupKey: "openship-db-approvers", isActive: true, policies: [], myOpenGrant: null }],
            }),
          grants: () => of([grant(g)]),
          openSession: () => of({ session_id: "s-1" }),
          schema: () => of(SCHEMA),
          query: () => of(result),
          audit: () => of([]),
          savedQueries: () => of([]),
          closeSession: () => of(null),
          ...api,
        },
      },
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ grantId: "g-1" }) } } },
      { provide: HisHopeI18nService, useValue: { t: (_key: string, fallback?: string) => fallback ?? _key, locale: () => "en" } },
    ],
  }).overrideComponent(SqlConsolePageComponent, { set: { template: "" } });
  const fixture = TestBed.createComponent(SqlConsolePageComponent);
  const page = fixture.componentInstance;
  page.ngOnInit();
  return page;
}

describe("SqlConsolePageComponent", () => {
  afterEach(() => TestBed.resetTestingModule());

  it("opens one gateway session, loads the schema and reuses the session for every statement", () => {
    const openSession = jasmine.createSpy("openSession").and.returnValue(of({ session_id: "s-1" }));
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ openSession, query });
    expect(page.schema?.schemas.length).toBe(2);
    page.active!.sql = "SELECT id, email FROM leads";
    page.run();
    page.run();
    expect(openSession).toHaveBeenCalledTimes(1);
    expect(query).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT id, email FROM leads", source: "replica" });
    expect(page.active!.result?.rows[0][1]).toBe("•••");
    page.ngOnDestroy();
  });

  it("needs a reason before reading from the leader and sends it", () => {
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ query });
    page.active!.sql = "SELECT 1";
    page.form.patchValue({ source: "leader" });
    expect(page.canRun).toBeFalse();
    page.form.patchValue({ reason: "replica lag during incident" });
    expect(page.canRun).toBeTrue();
    page.run();
    expect(query).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT 1", source: "leader", reason: "replica lag during incident" });
    page.ngOnDestroy();
  });

  it("shows the statement error with sqlstate and hint without dropping the session", () => {
    const query = jasmine.createSpy("query").and.returnValue(
      throwError(() => new HttpErrorResponse({
        status: 422,
        error: { error: "statement_error", message: 'column "nme" does not exist', sqlstate: "42703", position: 8, hint: 'Perhaps "name".' },
      })),
    );
    const page = setup({ query });
    page.active!.sql = "SELECT nme FROM t";
    page.run();
    expect(page.active!.error?.sqlstate).toBe("42703");
    expect(page.active!.error?.hint).toContain("name");
    expect(page.sessionId).toBe("s-1");
    expect(page.running).toBeFalse();
    page.ngOnDestroy();
  });

  it("explains into a plan tree", () => {
    const explain = jasmine.createSpy("explain").and.returnValue(of({ plan: [{ Plan: { "Node Type": "Seq Scan", "Relation Name": "orders", "Plan Rows": 250000 } }] }));
    const page = setup({ explain });
    page.active!.sql = "SELECT * FROM orders";
    page.explain();
    expect(explain).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT * FROM orders", source: "replica" });
    expect(page.active!.plan?.[0].node).toBe("Seq Scan");
    expect(page.active!.plan?.[0].warning).toContain("Seq Scan");
    page.ngOnDestroy();
  });

  it("loads more rows with the next offset and appends them", () => {
    const first: DbQueryResult = { columns: ["n"], rows: Array.from({ length: 100 }, (_, i) => [i]), truncated: true, rows_affected: null, notice: null };
    const second: DbQueryResult = { columns: ["n"], rows: Array.from({ length: 100 }, (_, i) => [100 + i]), truncated: true, rows_affected: null, notice: null };
    const query = jasmine.createSpy("query").and.returnValues(of(first), of(second));
    const page = setup({ query });
    page.active!.sql = "SELECT n FROM big";
    page.run();
    expect(page.canLoadMore(page.active!)).toBeTrue();
    page.loadMore();
    expect(query.calls.mostRecent().args[2]).toEqual({ sql: "SELECT n FROM big", source: "replica", offset: 100 });
    expect(page.active!.result!.rows.length).toBe(200);
    expect(page.active!.result!.rows[150][0]).toBe(150);
    page.ngOnDestroy();
  });

  it("keeps a write transaction open until commit and cancels a running statement", () => {
    const commit = jasmine.createSpy("commit").and.returnValue(of({}));
    const query = jasmine.createSpy("query").and.returnValue(of({ columns: [], rows: [], truncated: false, rows_affected: 1, notice: null }));
    const page = setup({ query, commit }, { level: "write" });
    page.active!.sql = "UPDATE orders SET status = 'paid' WHERE id = 7";
    page.run();
    expect(page.transactionOpen).toBeTrue();
    expect(page.lastRowsAffected).toBe(1);
    expect(query.calls.mostRecent().args[2]).toEqual({ sql: "UPDATE orders SET status = 'paid' WHERE id = 7" });
    page.commit();
    expect(commit).toHaveBeenCalledWith("g-1", "s-1");
    expect(page.transactionOpen).toBeFalse();

    const cancel = jasmine.createSpy("cancel").and.returnValue(of({ cancelled: true }));
    const running = setup({ cancel, query: () => of() as never });
    running.active!.sql = "SELECT pg_sleep(30)";
    running.run();
    expect(running.running).toBeTrue();
    running.cancel();
    expect(cancel).toHaveBeenCalledWith("g-1", "s-1");
    expect(running.message).toBe("");

    const notReached = setup({ cancel: () => of({ cancelled: false }), query: () => of() as never });
    notReached.active!.sql = "SELECT pg_sleep(30)";
    notReached.run();
    notReached.cancel();
    expect(notReached.message).toContain("could not be stopped");
    notReached.ngOnDestroy();
    running.ngOnDestroy();
    page.ngOnDestroy();
  });

  it("makes the editor read-only once the grant has ended and warns 5 minutes before", () => {
    const ended = setup({}, { expiresAt: new Date(Date.now() - 1000).toISOString() });
    expect(ended.expired).toBeTrue();
    ended.active!.sql = "SELECT 1";
    expect(ended.canRun).toBeFalse();
    ended.ngOnDestroy();
    const soon = setup({}, { expiresAt: new Date(Date.now() + 4 * 60_000).toISOString() });
    expect(soon.endingSoon).toBeTrue();
    expect(soon.expired).toBeFalse();
    soon.ngOnDestroy();
  });

  it("saves the tab as a new query, then updates it under the same name", () => {
    const saveQuery = jasmine.createSpy("saveQuery").and.returnValue(of({ id: "q-1", db: "x", name: "Leads", sql: "SELECT 1", createdAt: "", updatedAt: "", shared: false, mine: true, ownerEmail: null, visibility: "private" as const, folder: null, favorite: false }));
    const updateSavedQuery = jasmine.createSpy("updateSavedQuery").and.returnValue(of({ id: "q-1", db: "x", name: "Leads", sql: "SELECT 2", createdAt: "", updatedAt: "", shared: false, mine: true, ownerEmail: null, visibility: "private" as const, folder: null, favorite: false }));
    const savedQueries = jasmine.createSpy("savedQueries").and.returnValues(of([]), ...Array(3).fill(of([{ id: "q-1", db: "x", name: "Leads", sql: "SELECT 1", createdAt: "", updatedAt: "", shared: false, mine: true, ownerEmail: null, visibility: "private" as const, folder: null, favorite: false }])));
    const page = setup({ saveQuery, updateSavedQuery, savedQueries });
    page.active!.sql = "SELECT 1";
    page.form.patchValue({ saveName: "Leads" });
    page.saveQuery();
    expect(saveQuery).toHaveBeenCalledWith({ db: "osdb_bf422962c66fb81ed15531d03a46af77", name: "Leads", sql: "SELECT 1", folder: null });
    expect(page.active!.title).toBe("Leads");
    page.active!.sql = "SELECT 2";
    page.saveQuery();
    expect(updateSavedQuery).toHaveBeenCalledWith("q-1", jasmine.objectContaining({ sql: "SELECT 2" }));
    page.ngOnDestroy();
  });

  it("opens SELECT 100 from the schema tree in a new tab and runs it", async () => {
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ query });
    page.selectTop("orders");
    expect(page.tabs.length).toBe(2);
    expect(page.active!.sql).toBe("SELECT *\nFROM orders\nLIMIT 100;");
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(query).toHaveBeenCalled();
    page.ngOnDestroy();
  });

  it("computes the load-more offset within the gateway limit and formats cells", () => {
    expect(nextOffset(100)).toBe(100);
    expect(nextOffset(250)).toBe(200);
    expect(nextOffset(50)).toBeNull();
    expect(nextOffset(1000)).toBeNull();
    expect(formatCell(null)).toBe("NULL");
    expect(formatCell({ a: 1 })).toBe('{"a":1}');
  });

  it("titles the page with the catalog name, names the source and guesses column types from the schema", () => {
    const query = jasmine.createSpy("query").and.returnValue(of({ columns: ["id", "email", "total"], rows: [[1, "•••", 3]], truncated: false, rows_affected: null, notice: null }));
    const page = setup({ query });
    expect(page.pageTitle).toBe("ContentService");
    expect(page.subtitle).toContain("osdb_bf422962c66fb81ed15531d03a46af77");
    page.active!.sql = "SELECT o.id, c.email, 3 AS total FROM orders o JOIN customers c ON o.customer_id = c.id";
    page.run();
    // "id" is bigint in both tables (one type), "email" only in customers, "total" is computed.
    expect(page.columnTypes(page.active!)).toEqual(["bigint", "text", ""]);
    expect(page.sourceLabel(page.active!)).toBe("Replica");
    page.form.patchValue({ source: "leader", reason: "replica lag during incident" });
    page.run();
    expect(page.sourceLabel(page.active!)).toBe("Leader");
    expect(["Ctrl+Enter", "⌘↵"]).toContain(page.runShortcut);
    page.ngOnDestroy();
  });

  it("opens a table viewer tab and a diagram tab, and the viewer runs on the console session", () => {
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ query });
    page.openTable({ schema: "public", table: "customers" });
    expect(page.active!.kind).toBe("table");
    expect(page.tableOf(page.active!)?.name).toBe("customers");
    expect(page.canRun).toBeFalse();
    page.openTable({ schema: "public", table: "customers" });
    expect(page.tabs.filter((t) => t.kind === "table").length).toBe(1);
    page.viewerRun("SELECT * FROM public.customers LIMIT 101 OFFSET 0").subscribe();
    expect(query).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT * FROM public.customers LIMIT 101 OFFSET 0", source: "replica" });
    expect(page.maskedLevel).toBeTrue();
    expect(page.hasTab("erd")).toBeFalse();
    page.openDiagram();
    expect(page.active!.kind).toBe("erd");
    expect(page.hasTab("erd")).toBeTrue();
    page.openHistory();
    expect(page.active!.kind).toBe("history");
    page.openStatement("SELECT * FROM orders WHERE id = $1");
    expect(page.active!.kind).toBe("sql");
    expect(page.active!.sql).toContain("$1");
    expect(page.sqlTabs.length).toBe(2);
    page.ngOnDestroy();
  });

  it("shares an own query only after the warning and opens a query shared by someone else as a copy", () => {
    const shareSavedQuery = jasmine.createSpy("shareSavedQuery").and.returnValue(of({}));
    const page = setup({ shareSavedQuery });
    const mine = { id: "q-1", db: "x", name: "Mine", sql: "SELECT 1", createdAt: "", updatedAt: "", shared: false, mine: true, ownerEmail: null, visibility: "private" as const, folder: null, favorite: false };
    const theirs = { id: "q-2", db: "x", name: "Theirs", sql: "SELECT 2", createdAt: "", updatedAt: "", shared: true, mine: false, ownerEmail: "b@example.test", visibility: "team" as const, folder: null, favorite: false };
    const confirmSpy = spyOn(window, "confirm").and.returnValue(false);
    page.toggleShare(mine);
    expect(shareSavedQuery).not.toHaveBeenCalled();
    confirmSpy.and.returnValue(true);
    page.toggleShare(mine);
    expect(shareSavedQuery).toHaveBeenCalledWith("q-1", true);
    expect(confirmSpy.calls.mostRecent().args[0]).toContain("values");
    page.toggleShare({ ...mine, shared: true });
    expect(shareSavedQuery).toHaveBeenCalledWith("q-1", false);
    expect(confirmSpy).toHaveBeenCalledTimes(2);
    page.toggleShare(theirs);
    expect(shareSavedQuery).toHaveBeenCalledTimes(2);
    page.openSaved(theirs);
    expect(page.active!.savedQueryId).toBeNull();
    expect(page.active!.sql).toBe("SELECT 2");
    page.ngOnDestroy();
  });

  it("sorts favorites first, then folders, and toggles a favorite", () => {
    const favoriteSavedQuery = jasmine.createSpy("favoriteSavedQuery").and.returnValue(of({}));
    const page = setup({ favoriteSavedQuery });
    const base = { db: "x", sql: "SELECT 1", createdAt: "", updatedAt: "", shared: false, mine: true, ownerEmail: null, visibility: "private" as const };
    const sorted = sortSnippets([
      { ...base, id: "a", name: "zeta", folder: null, favorite: false },
      { ...base, id: "b", name: "alpha", folder: "Reports", favorite: false },
      { ...base, id: "c", name: "beta", folder: null, favorite: true },
    ]);
    expect(sorted.map((q) => q.id)).toEqual(["c", "b", "a"]);
    page.toggleFavorite(sorted[1]);
    expect(favoriteSavedQuery).toHaveBeenCalledWith("b", true);
    page.ngOnDestroy();
  });
});
