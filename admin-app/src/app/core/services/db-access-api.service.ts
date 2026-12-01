import { HttpClient, HttpResponse } from "@angular/common/http";
import { Injectable, inject } from "@angular/core";
import { Observable } from "rxjs";
import { environment } from "../../../environments/environment";
import type { DbSchema } from "../../features/db-access/console/sql-text";

export type DbAccessLevel = "read" | "read-unmasked" | "write" | "ddl";
export type DbDataClass = "public" | "internal" | "sensitive" | "secret";
export type DbAccessGrantStatus =
  | "pending"
  | "active"
  | "rejected"
  | "revoked"
  | "expired"
  | "cancelled";

export const DB_ACCESS_LEVELS: readonly DbAccessLevel[] = [
  "read",
  "read-unmasked",
  "write",
  "ddl",
];
export const DB_DATA_CLASSES: readonly DbDataClass[] = [
  "public",
  "internal",
  "sensitive",
  "secret",
];

/** What section 4 of the design demands for one level on one database. */
export interface DbAccessLevelPolicy {
  level: DbAccessLevel;
  allowed: boolean;
  requiredApprovals: number;
  maxMinutes: number;
  requiresTicket: boolean;
  requiresPasskey: boolean;
  breakGlass: boolean;
  selfService: boolean;
}

export interface DbAccessDatabase {
  id: string;
  name: string;
  displayName: string;
  service: string | null;
  dataClass: DbDataClass;
  approverGroupKey: string;
  isActive: boolean;
  policies: DbAccessLevelPolicy[];
  myOpenGrant: DbAccessGrant | null;
}

export interface DbAccessCatalog {
  enabled: boolean;
  exportEnabled: boolean;
  isApprover: boolean;
  isSuperAdmin: boolean;
  isReader: boolean;
  databases: DbAccessDatabase[];
}

export interface DbAccessApproval {
  approverEmail: string;
  decision: "approve" | "reject";
  comment: string | null;
  withPasskey: boolean;
  decidedAt: string;
}

export interface DbAccessGrant {
  id: string;
  databaseId: string;
  db: string;
  dataClass: DbDataClass;
  level: DbAccessLevel;
  export: boolean;
  reason: string;
  ticketRef: string | null;
  durationMinutes: number;
  requiredApprovals: number;
  requiresPasskey: boolean;
  breakGlass: boolean;
  approverGroupKey: string;
  status: DbAccessGrantStatus;
  requestedBy: string;
  requestedByEmail: string;
  requestedAt: string;
  pendingUntil: string;
  activatedAt: string | null;
  expiresAt: string | null;
  closedByEmail: string | null;
  closedAt: string | null;
  closeReason: string | null;
  approvals: DbAccessApproval[];
  requestedByMe: boolean;
  canDecide: boolean;
  remainingMinutes: number;
}

export interface CreateDbAccessGrantRequest {
  databaseId: string;
  level: DbAccessLevel;
  durationMinutes: number;
  reason: string;
  ticketRef: string | null;
  export: boolean;
}

export interface DbAccessDatabaseRequest {
  name?: string;
  displayName: string;
  service: string | null;
  dataClass: DbDataClass;
  approverGroupKey: string | null;
  isActive: boolean;
}

export interface DbColumnClassification {
  id: string;
  db: string;
  schema: string;
  table: string;
  column: string;
  label: string;
  mask: string;
  changedAt: string;
  changedByEmail: string;
}

export interface DbColumnClassificationChange {
  id: string;
  action: "upsert" | "delete";
  db: string;
  schema: string;
  table: string;
  column: string;
  label: string | null;
  mask: string | null;
  reason: string;
  status: "pending" | "applied" | "rejected";
  requestedByEmail: string;
  requestedAt: string;
  decidedByEmail: string | null;
  decidedAt: string | null;
  requestedByMe: boolean;
}

export interface ProposeClassificationChange {
  action: "upsert" | "delete";
  db: string;
  schema: string;
  table: string;
  column: string;
  label: string | null;
  mask: string | null;
  reason: string;
}

export interface DbAccessAuditRecord {
  id: string;
  time: string;
  grantId: string;
  userId: string;
  email: string | null;
  db: string;
  level: string;
  source: "replica" | "leader";
  sourceReason: string | null;
  statementFingerprint: string | null;
  statementNormalized: string | null;
  statementSha256: string;
  rowsReturned: number;
  rowsAffected: number;
  durationMs: number;
  outcome: "ok" | "blocked" | "error";
  blockReason: string | null;
  masked: boolean;
  exportSha256: string | null;
}

export interface DbAccessAuditFilter {
  /** Only the caller's own statements (console history), whatever their role. */
  mine?: boolean;
  db?: string;
  grantId?: string;
  outcome?: string;
  take?: number;
}

/** db-access-gateway query result (contract section 16), passed through by the BFF. */
export interface DbQueryResult {
  columns: string[];
  rows: unknown[][];
  truncated: boolean;
  rows_affected: number | null;
  notice: string | null;
}

export interface DbQueryRequest {
  sql: string;
  source?: "replica" | "leader";
  reason?: string;
  /** 16.2: 0-900 in steps of 100, "load more" within the 1 000-row limit. */
  offset?: number;
}

/** Gateway error body (16.1/16.2), passed through by the BFF. `position` is Postgres' 1-based offset. */
export interface DbStatementError {
  error: string;
  message: string;
  sqlstate?: string;
  position?: number;
  hint?: string;
  detail?: string;
}

/** `EXPLAIN (FORMAT JSON, VERBOSE, COSTS)` without ANALYZE. */
export interface DbExplainResult {
  plan: unknown;
}

export interface DbSavedQuery {
  id: string;
  db: string;
  name: string;
  sql: string;
  createdAt: string;
  updatedAt: string;
  /** Shared with people who hold an active grant on this database. */
  shared: boolean;
  /** False for a query someone else shared (read-only). */
  mine: boolean;
  ownerEmail: string | null;
  /** private (default) or team: visible to everyone holding an active grant on this database (design 18.1). */
  visibility: "private" | "team";
  folder: string | null;
  /** The caller's own favorite mark. */
  favorite: boolean;
}

/** Favorites first, then by folder (no folder last) and name. */
export function sortSnippets(snippets: DbSavedQuery[]): DbSavedQuery[] {
  return [...snippets].sort(
    (a, b) =>
      Number(b.favorite) - Number(a.favorite) ||
      (a.folder ?? "\uffff").localeCompare(b.folder ?? "\uffff") ||
      a.name.localeCompare(b.name),
  );
}

/**
 * IdentityService Database Access (openship docs/security/db-access-design.md). The SQL console calls
 * go through IdentityService, which mints the gateway session token; the browser never holds it.
 */
@Injectable({ providedIn: "root" })
export class DbAccessApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.adminApiUrl}/db-access`;

  catalog(): Observable<DbAccessCatalog> {
    return this.http.get<DbAccessCatalog>(`${this.baseUrl}/catalog`);
  }

  /** Super admin, fresh MFA. */
  addDatabase(request: DbAccessDatabaseRequest): Observable<unknown> {
    return this.http.post(`${this.baseUrl}/catalog`, request);
  }

  /** Super admin, fresh MFA. */
  updateDatabase(id: string, request: DbAccessDatabaseRequest): Observable<unknown> {
    return this.http.put(`${this.baseUrl}/catalog/${encodeURIComponent(id)}`, request);
  }

  grants(scope: "mine" | "approvals" | "all"): Observable<DbAccessGrant[]> {
    return this.http.get<DbAccessGrant[]>(`${this.baseUrl}/grants`, {
      params: { scope },
    });
  }

  /** Fresh MFA (a passkey on secret databases). */
  request(request: CreateDbAccessGrantRequest): Observable<DbAccessGrant> {
    return this.http.post<DbAccessGrant>(`${this.baseUrl}/grants`, request);
  }

  /** Another member of the approver group, fresh MFA (passkey on secret). */
  approve(id: string, comment: string | null): Observable<DbAccessGrant> {
    return this.http.post<DbAccessGrant>(
      `${this.baseUrl}/grants/${encodeURIComponent(id)}/approve`,
      { comment },
    );
  }

  reject(id: string, comment: string | null): Observable<DbAccessGrant> {
    return this.http.post<DbAccessGrant>(
      `${this.baseUrl}/grants/${encodeURIComponent(id)}/reject`,
      { comment },
    );
  }

  revoke(id: string, reason: string | null): Observable<DbAccessGrant> {
    return this.http.post<DbAccessGrant>(
      `${this.baseUrl}/grants/${encodeURIComponent(id)}/revoke`,
      { reason },
    );
  }

  classification(db?: string): Observable<DbColumnClassification[]> {
    return this.http.get<DbColumnClassification[]>(
      `${this.baseUrl}/column-classification`,
      { params: db ? { db } : {} },
    );
  }

  classificationChanges(): Observable<DbColumnClassificationChange[]> {
    return this.http.get<DbColumnClassificationChange[]>(
      `${this.baseUrl}/column-classification/changes`,
    );
  }

  proposeClassification(
    change: ProposeClassificationChange,
  ): Observable<DbColumnClassificationChange> {
    return this.http.post<DbColumnClassificationChange>(
      `${this.baseUrl}/column-classification/changes`,
      change,
    );
  }

  decideClassification(
    id: string,
    approve: boolean,
  ): Observable<DbColumnClassificationChange> {
    return this.http.post<DbColumnClassificationChange>(
      `${this.baseUrl}/column-classification/changes/${encodeURIComponent(id)}/${approve ? "approve" : "reject"}`,
      {},
    );
  }

  audit(filter: DbAccessAuditFilter = {}): Observable<DbAccessAuditRecord[]> {
    const params: Record<string, string> = {};
    if (filter.mine) params["mine"] = "true";
    if (filter.db) params["db"] = filter.db;
    if (filter.grantId) params["grantId"] = filter.grantId;
    if (filter.outcome) params["outcome"] = filter.outcome;
    if (filter.take) params["take"] = String(filter.take);
    return this.http.get<DbAccessAuditRecord[]>(`${this.baseUrl}/audit`, { params });
  }

  // ── SQL console (BFF) ───────────────────────────────────────────────────

  private sessions(grantId: string): string {
    return `${this.baseUrl}/grants/${encodeURIComponent(grantId)}/sessions`;
  }

  openSession(grantId: string): Observable<{ session_id: string }> {
    return this.http.post<{ session_id: string }>(this.sessions(grantId), {});
  }

  query(grantId: string, sessionId: string, request: DbQueryRequest): Observable<DbQueryResult> {
    return this.http.post<DbQueryResult>(
      `${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/query`,
      request,
    );
  }

  /** Tables, columns, keys, indexes and functions visible to the grant's user (cached 5 min on the gateway). */
  schema(grantId: string, sessionId: string, refresh = false): Observable<DbSchema> {
    return this.http.get<DbSchema>(`${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/schema`, {
      params: refresh ? { refresh: "true" } : {},
    });
  }

  explain(grantId: string, sessionId: string, request: DbQueryRequest): Observable<DbExplainResult> {
    return this.http.post<DbExplainResult>(
      `${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/explain`,
      { sql: request.sql, source: request.source, reason: request.reason },
    );
  }

  /** Cancels the statement running in this session (pg_cancel_backend on its own backend). */
  cancel(grantId: string, sessionId: string): Observable<{ cancelled: boolean }> {
    return this.http.post<{ cancelled: boolean }>(`${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/cancel`, {});
  }

  commit(grantId: string, sessionId: string): Observable<unknown> {
    return this.http.post(`${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/commit`, {});
  }

  rollback(grantId: string, sessionId: string): Observable<unknown> {
    return this.http.post(`${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/rollback`, {});
  }

  /** CSV (at most 10 000 rows, masked like the screen); audited with its sha256. */
  export(grantId: string, sessionId: string, sql: string): Observable<HttpResponse<Blob>> {
    return this.http.post(
      `${this.sessions(grantId)}/${encodeURIComponent(sessionId)}/export`,
      { sql },
      { observe: "response", responseType: "blob" },
    );
  }

  /** Design 18.7: a chart PNG counts as an export (export flag needed); audited with its hash, never values. */
  recordChartExport(
    grantId: string,
    body: { chartType: string; columns: string[]; rowCount: number; sha256: string },
  ): Observable<unknown> {
    return this.http.post(`${this.baseUrl}/grants/${encodeURIComponent(grantId)}/chart-exports`, body);
  }

  closeSession(grantId: string, sessionId: string): Observable<unknown> {
    return this.http.delete(`${this.sessions(grantId)}/${encodeURIComponent(sessionId)}`);
  }

  // ── Saved queries (the caller's own) ────────────────────────────────────

  savedQueries(db?: string): Observable<DbSavedQuery[]> {
    return this.http.get<DbSavedQuery[]>(`${this.baseUrl}/saved-queries`, { params: db ? { db } : {} });
  }

  saveQuery(query: { db: string; name: string; sql: string; folder?: string | null }): Observable<DbSavedQuery> {
    return this.http.post<DbSavedQuery>(`${this.baseUrl}/saved-queries`, query);
  }

  updateSavedQuery(id: string, query: { db: string; name: string; sql: string; folder?: string | null }): Observable<DbSavedQuery> {
    return this.http.put<DbSavedQuery>(`${this.baseUrl}/saved-queries/${encodeURIComponent(id)}`, query);
  }

  /** Owner only; needs openship-db-readers or an approver group. The full text is shared. */
  shareSavedQuery(id: string, shared: boolean): Observable<DbSavedQuery> {
    return this.http.post<DbSavedQuery>(`${this.baseUrl}/saved-queries/${encodeURIComponent(id)}/visibility`, {
      visibility: shared ? "team" : "private",
    });
  }

  /** Own snippets and team snippets one can see; the mark is private to the caller. */
  favoriteSavedQuery(id: string, favorite: boolean): Observable<unknown> {
    const url = `${this.baseUrl}/saved-queries/${encodeURIComponent(id)}/favorite`;
    return favorite ? this.http.put(url, {}) : this.http.delete(url);
  }

  deleteSavedQuery(id: string): Observable<unknown> {
    return this.http.delete(`${this.baseUrl}/saved-queries/${encodeURIComponent(id)}`);
  }
}
