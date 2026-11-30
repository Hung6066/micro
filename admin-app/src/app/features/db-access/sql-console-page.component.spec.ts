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
import { SqlConsolePageComponent, formatCell } from "./sql-console-page.component";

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
    activatedAt: "2026-11-30T01:05:00Z",
    expiresAt: "2026-11-30T02:05:00Z",
    closedByEmail: null,
    closedAt: null,
    closeReason: null,
    approvals: [],
    requestedByMe: true,
    canDecide: false,
    remainingMinutes: 42,
    ...overrides,
  };
}

const result: DbQueryResult = { columns: ["id", "email"], rows: [[1, "•••"]], truncated: false, rows_affected: null, notice: null };

function setup(api: Partial<DbAccessApiService>, level: DbAccessGrant["level"] = "read") {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [SqlConsolePageComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: DbAccessApiService,
        useValue: {
          catalog: () => of({ enabled: true, exportEnabled: true, isApprover: false, isSuperAdmin: false, isReader: false, databases: [] }),
          grants: () => of([grant({ level })]),
          openSession: () => of({ session_id: "s-1" }),
          query: () => of(result),
          closeSession: () => of(null),
          ...api,
        },
      },
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ grantId: "g-1" }) } } },
      {
        provide: HisHopeI18nService,
        useValue: { t: (_key: string, fallback?: string) => fallback ?? _key, locale: () => "en" },
      },
    ],
  }).overrideComponent(SqlConsolePageComponent, { set: { template: "" } });
  const fixture = TestBed.createComponent(SqlConsolePageComponent);
  fixture.componentInstance.ngOnInit();
  return fixture.componentInstance;
}

describe("SqlConsolePageComponent", () => {
  it("opens one gateway session and reuses it for every statement", () => {
    const openSession = jasmine.createSpy("openSession").and.returnValue(of({ session_id: "s-1" }));
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ openSession, query });
    page.form.patchValue({ sql: "SELECT id, email FROM leads" });
    page.run();
    page.run();
    expect(openSession).toHaveBeenCalledTimes(1);
    expect(query).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT id, email FROM leads", source: "replica" });
    expect(page.result?.rows[0][1]).toBe("•••");
  });

  it("needs a reason before reading from the leader and sends it", () => {
    const query = jasmine.createSpy("query").and.returnValue(of(result));
    const page = setup({ query });
    page.form.patchValue({ sql: "SELECT 1", source: "leader" });
    expect(page.canRun).toBeFalse();
    page.form.patchValue({ reason: "replica lag during incident" });
    expect(page.canRun).toBeTrue();
    page.run();
    expect(query).toHaveBeenCalledWith("g-1", "s-1", { sql: "SELECT 1", source: "leader", reason: "replica lag during incident" });
  });

  it("keeps a write transaction open until commit", () => {
    const commit = jasmine.createSpy("commit").and.returnValue(of({}));
    const query = jasmine.createSpy("query").and.returnValue(of({ ...result, columns: [], rows: [], rows_affected: 1, notice: "1 row(s) affected; transaction open: commit or rollback" }));
    const page = setup({ query, commit }, "write");
    page.form.patchValue({ sql: "UPDATE orders SET status = 'paid' WHERE id = 7" });
    page.run();
    expect(page.transactionOpen).toBeTrue();
    expect(query.calls.mostRecent().args[2]).toEqual({ sql: "UPDATE orders SET status = 'paid' WHERE id = 7" });
    page.commit();
    expect(commit).toHaveBeenCalledWith("g-1", "s-1");
    expect(page.transactionOpen).toBeFalse();
  });

  it("drops a session the gateway closed and shows its message", () => {
    const query = jasmine.createSpy("query").and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 403, error: { error: "grant_revoked", message: "grant was revoked" } })),
    );
    const page = setup({ query });
    page.form.patchValue({ sql: "SELECT 1" });
    page.run();
    expect(page.message).toBe("grant was revoked");
    expect(page.sessionId).toBeNull();
  });

  it("closes the gateway session when leaving the page", () => {
    const closeSession = jasmine.createSpy("closeSession").and.returnValue(of(null));
    const page = setup({ closeSession });
    page.form.patchValue({ sql: "SELECT 1" });
    page.run();
    page.ngOnDestroy();
    expect(closeSession).toHaveBeenCalledWith("g-1", "s-1");
  });

  it("offers export only when the grant and the server allow it", () => {
    const page = setup({ grants: () => of([grant({ export: true })]) });
    expect(page.canExport).toBeTrue();
    const noExport = setup({});
    expect(noExport.canExport).toBeFalse();
  });

  it("formats NULL and objects", () => {
    expect(formatCell(null)).toBe("NULL");
    expect(formatCell({ a: 1 })).toBe('{"a":1}');
    expect(formatCell(3)).toBe("3");
  });
});
