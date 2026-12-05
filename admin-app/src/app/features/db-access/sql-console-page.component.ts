import { CONSOLE_CONTROL_STYLES } from "./console/console-styles";
import { describeConsoleError } from "./console/console-errors";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  HostListener,
  OnDestroy,
  OnInit,
  QueryList,
  ViewChildren,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { ActivatedRoute, RouterLink } from "@angular/router";
import { FormControl, FormGroup, ReactiveFormsModule } from "@angular/forms";
import { Observable, map, of, switchMap } from "rxjs";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  DbAccessApiService,
  DbAccessAuditRecord,
  DbAccessCatalog,
  DbAccessGrant,
  DbQueryRequest,
  DbQueryResult,
  DbSavedQuery,
  DbStatementError,
  DbAiMode,
  DbRowEdit,
  DbIndexAdvice,
  DbObjectType,
  DbStatsOrder,
  DbAiRequest,
  DbAiResponse,
  sortSnippets,
} from "../../core/services/db-access-api.service";
import { SqlEditorComponent } from "./console/sql-editor.component";
import { SchemaTreeComponent } from "./console/schema-tree.component";
import { ResultGridComponent } from "./console/result-grid.component";
import { PlanTreeComponent } from "./console/plan-tree.component";
import { TableViewerComponent } from "./console/table-viewer.component";
import { ErdComponent } from "./console/erd.component";
import { QueryHistoryComponent } from "./console/query-history.component";
import { ChartExport, ResultChartComponent } from "./console/result-chart.component";
import { AiAssistantComponent } from "./console/ai-assistant.component";
import { PerformanceComponent } from "./console/performance.component";
import { AdvisorComponent } from "./console/advisor.component";
import { ObjectsComponent } from "./console/objects.component";
import { IndexAdviceComponent } from "./console/index-advice.component";
import { missingExtension } from "./console/advanced";
import { DbSchema, PlanRow, Statement, errorOffset, findTable, flattenPlan, formatCountdown, normalizeSchema, tableRefs } from "./console/sql-text";

export const LEADER_REASON_MIN_LENGTH = 5;
/** Gateway limit (section 6): at most 1 000 rows, fetched in pages of 100 with `offset`. */
export const MAX_ROWS = 1000;
export const WARN_BEFORE_END_MS = 5 * 60_000;

/** Renders one result cell; masked values arrive already masked from the gateway. */
export function formatCell(value: unknown): string {
  if (value === null || value === undefined) return "NULL";
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

/** Offset for "load more": the gateway takes 0-900 in steps of 100 (contract 16.2). */
export function nextOffset(loadedRows: number): number | null {
  const offset = Math.floor(loadedRows / 100) * 100;
  return offset >= 100 && offset <= 900 ? offset : null;
}

export interface ConsoleTab {
  id: number;
  /**
   * sql = editor; table = table viewer/editor; erd = schema diagram; history = my statements; performance, advisor,
   * objects = section 18 views.
   */
  kind: "sql" | "table" | "erd" | "history" | "performance" | "advisor" | "objects";
  tableRef: { schema: string; table: string } | null;
  title: string;
  sql: string;
  result: DbQueryResult | null;
  plan: PlanRow[] | null;
  /** 18.6: index advisor result for the last statement. */
  advice: DbIndexAdvice | null;
  error: DbStatementError | null;
  lastStatement: Statement | null;
  lastRequest: DbQueryRequest | null;
  durationMs: number | null;
  savedQueryId: string | null;
  /** How the result is shown: the grid (default) or a chart (design 18.7). */
  view: "table" | "chart";
}

/**
 * SQL console for one active grant (design section 17, contract 16.2). Every call goes to IdentityService,
 * which mints a fresh session token and forwards to db-access-gateway; statements are checked, limited,
 * masked and audited there. Several tabs share one gateway session (one connection, one transaction).
 */
@Component({
  selector: "app-sql-console-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    RouterLink,
    HisHopeActionButtonComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTranslatePipe,
    SqlEditorComponent,
    SchemaTreeComponent,
    ResultGridComponent,
    PlanTreeComponent,
    TableViewerComponent,
    ErdComponent,
    QueryHistoryComponent,
    ResultChartComponent,
    AiAssistantComponent,
    PerformanceComponent,
    AdvisorComponent,
    ObjectsComponent,
    IndexAdviceComponent,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader [title]="pageTitle || ('admin.dbAccessConsole' | hhTranslate: 'SQL console')" [subtitle]="subtitle">
        <span class="countdown" [class.warn]="endingSoon" [class.over]="expired" role="timer" aria-live="polite">
          {{ "admin.dbAccessTimeLeft" | hhTranslate: "Time left" }}: {{ countdown }}
        </span>
        <a routerLink="/iam/db-access">{{ "admin.back" | hhTranslate: "Back" }}</a>
      </hh-page-header>

      @if (message) {
        <div class="banner danger" role="alert">{{ message }}</div>
      }
      @if (endingSoon && !expired) {
        <div class="banner warning" role="status">⚠ {{ "admin.dbAccessEndingSoon" | hhTranslate: "The grant ends in less than 5 minutes." }}</div>
      }
      @if (expired) {
        <div class="banner warning" role="status">
          {{ "admin.dbAccessGrantInactive" | hhTranslate: "This grant is not active any more." }}
          {{ "admin.dbAccessReadOnlyEditor" | hhTranslate: "The editor is read-only; your text is kept." }}
        </div>
      }

      <div class="layout">
        <aside class="side">
          <h2 class="panel-title">{{ "admin.dbAccessSchema" | hhTranslate: "Schema" }}</h2>
          <app-schema-tree
            [schema]="schema"
            [loading]="schemaLoading"
            (insert)="insertText($event)"
            (selectTop)="selectTop($event)"
            (openTable)="openTable($event)"
            (refresh)="loadSchema(true)"
          />
          <h2 class="panel-title">{{ "admin.dbAccessSaved" | hhTranslate: "Saved queries" }}</h2>
          <ul class="list">
            @for (query of savedQueries; track query.id; let i = $index) {
              @if (query.folder && (i === 0 || savedQueries[i - 1].folder !== query.folder || savedQueries[i - 1].favorite !== query.favorite)) {
                <li class="folder" aria-hidden="true">📁 {{ query.folder }}</li>
              }
              <li>
                <button
                  type="button"
                  class="star"
                  [class.on]="query.favorite"
                  (click)="toggleFavorite(query)"
                  [attr.aria-pressed]="query.favorite"
                  [attr.aria-label]="('admin.dbAccessFavorite' | hhTranslate: 'Favorite') + ' ' + query.name"
                >{{ query.favorite ? "★" : "☆" }}</button>
                <button type="button" class="link name" (click)="openSaved(query)" [title]="query.mine ? query.name : query.name + ' — ' + query.ownerEmail">
                  {{ query.name }}
                  @if (query.visibility === "team") {
                    <span class="badge-team">{{ "admin.dbAccessTeam" | hhTranslate: "team" }}</span>
                  }
                  @if (!query.mine) {
                    <span class="muted">· {{ query.ownerEmail }}</span>
                  }
                </button>
                @if (query.mine) {
                  <span class="saved-actions">
                    <button
                      type="button"
                      class="link share"
                      [class.on]="query.shared"
                      (click)="toggleShare(query)"
                      [title]="query.shared ? ('admin.dbAccessUnshare' | hhTranslate: 'Stop sharing') : ('admin.dbAccessShareTeam' | hhTranslate: 'Share with the team (people holding a grant on this database)')"
                      [attr.aria-pressed]="query.shared"
                      [attr.aria-label]="('admin.dbAccessShare' | hhTranslate: 'Share with readers who hold access') + ' ' + query.name"
                    >🔗</button>
                    <button type="button" class="link danger" (click)="deleteSaved(query)" [attr.aria-label]="('admin.delete' | hhTranslate: 'Delete') + ' ' + query.name">✕</button>
                  </span>
                }
              </li>
            } @empty {
              <li class="muted">{{ "admin.dbAccessNoSaved" | hhTranslate: "No saved queries for this database." }}</li>
            }
          </ul>
          <h2 class="panel-title">{{ "admin.dbAccessHistory" | hhTranslate: "My history" }}</h2>
          <ul class="list history">
            @for (item of history; track item.id) {
              <li>
                <button type="button" class="link mono" (click)="insertText(item.statementNormalized ?? '')" [title]="item.time">
                  {{ item.statementNormalized }}
                </button>
                <span class="muted">{{ item.outcome }}</span>
              </li>
            } @empty {
              <li class="muted">{{ "admin.dbAccessNoAudit" | hhTranslate: "No statements yet." }}</li>
            }
          </ul>
        </aside>

        <section class="main">
          <div class="tabs" role="tablist">
            @for (tab of tabs; track tab.id) {
              <span class="tab" [class.active]="tab.id === activeId">
                <button type="button" role="tab" [attr.aria-selected]="tab.id === activeId" (click)="activate(tab.id)">{{ tab.title }}</button>
                @if (tabs.length > 1) {
                  <button type="button" class="close" (click)="closeTab(tab.id)" [attr.aria-label]="'admin.close' | hhTranslate: 'Close'">✕</button>
                }
              </span>
            }
            <!-- Tools that open a tab: set apart from the open tabs so the same name never appears twice. -->
            <span class="tools" role="group" [attr.aria-label]="'admin.dbAccessOpenTabs' | hhTranslate: 'Open a tab'">
              <button type="button" class="link" (click)="addTab()" [title]="'admin.dbAccessNewTab' | hhTranslate: 'New tab'">
                + {{ "admin.dbAccessNewQuery" | hhTranslate: "New query" }}
              </button>
              @if (!hasTab("erd")) {
                <button type="button" class="link" (click)="openDiagram()" [title]="'admin.dbAccessDiagram' | hhTranslate: 'Schema diagram'">
                  ⧉ {{ "admin.dbAccessDiagramShort" | hhTranslate: "Diagram" }}
                </button>
              }
              @if (!hasTab("history")) {
                <button type="button" class="link" (click)="openHistory()">🕘 {{ "admin.dbAccessHistory" | hhTranslate: "My history" }}</button>
              }
              @if (!hasTab("performance")) {
                <button type="button" class="link" (click)="openTool('performance', 'admin.dbAccessPerformance', 'Performance')">
                  ⏱ {{ "admin.dbAccessPerformance" | hhTranslate: "Performance" }}
                </button>
              }
              @if (!hasTab("advisor")) {
                <button type="button" class="link" (click)="openTool('advisor', 'admin.dbAccessAdvisor', 'Advisor')">
                  ✓ {{ "admin.dbAccessAdvisor" | hhTranslate: "Advisor" }}
                </button>
              }
              @if (!hasTab("objects")) {
                <button type="button" class="link" (click)="openTool('objects', 'admin.dbAccessObjects', 'Objects')">
                  ⚙ {{ "admin.dbAccessObjects" | hhTranslate: "Objects" }}
                </button>
              }
            </span>
            <span class="target" [formGroup]="form">
              <label for="run-target">{{ "admin.dbAccessRunOn" | hhTranslate: "Run on" }}:</label>
              @if (isRead) {
                <select id="run-target" formControlName="source">
                  <option value="replica">{{ "admin.dbAccessReplica" | hhTranslate: "Replica" }}</option>
                  <option value="leader">{{ "admin.dbAccessLeader" | hhTranslate: "Leader (needs a reason)" }}</option>
                </select>
                @if (form.controls.source.value === "leader") {
                  <input
                    formControlName="reason"
                    maxlength="500"
                    class="reason"
                    [placeholder]="'admin.dbAccessLeaderReason' | hhTranslate: 'Why read from the leader?'"
                    [attr.aria-label]="'admin.dbAccessLeaderReason' | hhTranslate: 'Why read from the leader?'"
                    data-testid="leader-reason"
                  />
                }
              } @else {
                <strong id="run-target">{{ "admin.dbAccessLeaderOnly" | hhTranslate: "Leader" }}</strong>
              }
            </span>
          </div>

          @for (tab of tabs; track tab.id) {
            @if (tab.kind === "table" && tab.tableRef && tableOf(tab); as table) {
              <div [hidden]="tab.id !== activeId">
                <app-table-viewer
                  [schemaName]="tab.tableRef.schema"
                  [table]="table"
                  [maskedLevel]="maskedLevel"
                  [run]="viewerRun"
                  [level]="grant?.level"
                  [edit]="isWrite && !expired ? rowEdit : null"
                  (edited)="rowsEdited($event)"
                />
              </div>
            } @else if (tab.kind === "erd") {
              <div [hidden]="tab.id !== activeId">
                <app-erd [schema]="schema" (openTable)="openTable($event)" />
              </div>
            } @else if (tab.kind === "history" && grant) {
              <div [hidden]="tab.id !== activeId">
                <app-query-history [db]="grant.db" (open)="openStatement($event)" />
              </div>
            } @else if (tab.kind === "performance") {
              <div [hidden]="tab.id !== activeId">
                <app-db-performance [load]="loadStats" (open)="openStatement($event)" />
              </div>
            } @else if (tab.kind === "advisor") {
              <div [hidden]="tab.id !== activeId">
                <app-db-advisor [load]="loadAdvisor" [canDdl]="isDdl" (open)="openStatement($event)" />
              </div>
            } @else if (tab.kind === "objects") {
              <div [hidden]="tab.id !== activeId">
                <app-db-objects [load]="loadObjects" [canDdl]="isDdl && !expired" (open)="openStatement($event)" />
              </div>
            }
          }
          @for (tab of sqlTabs; track tab.id) {
            <div class="editor-wrap" [hidden]="tab.id !== activeId">
              <app-sql-editor
                [value]="tab.sql"
                [schema]="schema"
                [readOnly]="expired"
                (valueChange)="tab.sql = $event"
                (runRequested)="run()"
                (explainRequested)="explain()"
              />
            </div>
          }

          <form class="controls" [formGroup]="form" (ngSubmit)="run()" [hidden]="active?.kind !== 'sql'">
            <!-- Query actions on the left, saving on the right. -->
            <span class="group">
              <hh-action-button
                type="submit"
                kind="primary"
                icon="play_arrow"
                [disabled]="!canRun"
                [label]="('admin.dbAccessRun' | hhTranslate: 'Run') + ' (' + runShortcut + ')'"
              />
              <hh-action-button kind="secondary" icon="account_tree" [disabled]="!canRun" [label]="'admin.dbAccessExplain' | hhTranslate: 'Explain'" (pressed)="explain()" />
              <hh-action-button
                kind="secondary"
                icon="tips_and_updates"
                [disabled]="!canRun"
                [label]="'admin.dbAccessSuggestIndexes' | hhTranslate: 'Suggest indexes'"
                (pressed)="indexAdvice()"
              />
              @if (running) {
                <hh-action-button kind="danger" icon="stop" [label]="'admin.dbAccessStop' | hhTranslate: 'Stop'" (pressed)="cancel()" />
              }
              <hh-action-button kind="secondary" icon="format_align_left" [disabled]="expired" [label]="'admin.dbAccessFormat' | hhTranslate: 'Format'" (pressed)="format()" />
              <hh-action-button
                kind="secondary"
                icon="auto_awesome"
                [label]="'admin.dbAccessAi' | hhTranslate: 'AI assistant'"
                (pressed)="openAi(aiOpen ? null : 'write')"
              />
              @if (canExport) {
                <hh-action-button kind="secondary" icon="download" [disabled]="!canRun" [label]="'admin.dbAccessExportCsv' | hhTranslate: 'Export CSV'" (pressed)="exportCsv()" />
              }
            </span>
            <span class="group save">
              <input
                formControlName="saveFolder"
                maxlength="64"
                class="save-folder"
                [placeholder]="'admin.dbAccessFolder' | hhTranslate: 'Folder (optional)'"
                [attr.aria-label]="'admin.dbAccessFolder' | hhTranslate: 'Folder (optional)'"
              />
              <input
                formControlName="saveName"
                maxlength="128"
                class="save-name"
                [placeholder]="'admin.dbAccessSaveName' | hhTranslate: 'Name to save as'"
                [attr.aria-label]="'admin.dbAccessSaveName' | hhTranslate: 'Name to save as'"
              />
              <hh-action-button kind="secondary" icon="bookmark" [disabled]="!canSave" [label]="'admin.save' | hhTranslate: 'Save'" (pressed)="saveQuery()" />
            </span>
          </form>

          @if (isWrite && transactionOpen) {
            <div class="txbar" role="status">
              <span>{{ "admin.dbAccessTransactionOpen" | hhTranslate: "Transaction open" }} · {{ "admin.dbAccessRowsAffected" | hhTranslate: "Rows affected" }}: {{ lastRowsAffected }}</span>
              <hh-action-button kind="primary" icon="done_all" [disabled]="busy" [label]="'admin.dbAccessCommit' | hhTranslate: 'Commit'" (pressed)="commit()" />
              <hh-action-button kind="secondary" icon="undo" [disabled]="busy" [label]="'admin.dbAccessRollback' | hhTranslate: 'Roll back'" (pressed)="rollback()" />
            </div>
          }

          @if (aiOpen && active?.kind === "sql") {
            <app-ai-assistant
              [ask$]="aiAsk"
              [statement]="aiStatement"
              [error]="active?.error ?? null"
              [disabled]="expired"
              [initialMode]="aiMode"
              (insert)="insertText($event)"
              (closed)="openAi(null)"
            />
          }

          @if (active?.kind === "sql" ? active : null; as tab) {
            @if (tab.error) {
              <div class="error-box" role="alert">
                <strong>{{ tab.error.sqlstate ? "[" + tab.error.sqlstate + "] " : "" }}{{ tab.error.message }}</strong>
                @if (tab.error.detail) {
                  <div>{{ tab.error.detail }}</div>
                }
                @if (tab.error.hint) {
                  <div class="muted">{{ "admin.dbAccessHint" | hhTranslate: "Hint" }}: {{ tab.error.hint }}</div>
                }
                <div>
                  <button type="button" class="link" (click)="openAi('fix')">{{ "admin.dbAccessAiFixThis" | hhTranslate: "Ask the AI assistant to fix it" }}</button>
                </div>
              </div>
            }
            @if (tab.advice) {
              <app-index-advice [advice]="tab.advice" (open)="openStatement($event)" />
            } @else if (tab.plan) {
              <app-plan-tree [rows]="tab.plan" />
            } @else if (tab.result) {
              <p class="notice" data-testid="notice">
                {{ tab.result.rows.length }} {{ "admin.dbAccessRowsLabel" | hhTranslate: "rows" }}
                @if (tab.durationMs !== null) {
                  · {{ tab.durationMs }} ms
                }
                · {{ sourceLabel(tab) }}
                @if (tab.result.truncated) {
                  · {{ "admin.dbAccessTruncated" | hhTranslate: "truncated" }}
                }
                @if (tab.result.notice) {
                  · {{ tab.result.notice }}
                }
              </p>
              @if (tab.result.columns.length) {
                <div class="view-switch" role="tablist" [attr.aria-label]="'admin.dbAccessResultView' | hhTranslate: 'Result view'">
                  <button type="button" role="tab" class="link" [class.on]="tab.view === 'table'" [attr.aria-selected]="tab.view === 'table'" (click)="tab.view = 'table'">
                    ▦ {{ "admin.dbAccessTable" | hhTranslate: "Table" }}
                  </button>
                  <button type="button" role="tab" class="link" [class.on]="tab.view === 'chart'" [attr.aria-selected]="tab.view === 'chart'" (click)="tab.view = 'chart'">
                    📈 {{ "admin.dbAccessChart" | hhTranslate: "Chart" }}
                  </button>
                </div>
                @if (tab.view === "chart") {
                  <app-result-chart [columns]="tab.result.columns" [rows]="tab.result.rows" [canExport]="canExport" (exported)="saveChart($event)" />
                } @else {
                  <app-result-grid
                    [columns]="tab.result.columns"
                    [rows]="tab.result.rows"
                    [types]="columnTypes(tab)"
                    [canLoadMore]="canLoadMore(tab)"
                    (loadMore)="loadMore()"
                  />
                }
              }
            }
          }
        </section>
      </div>
    </hh-page-layout>
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      .layout {
        display: grid;
        grid-template-columns: auto 1fr;
        gap: var(--space-md);
        align-items: start;
      }
      .side {
        width: 18rem;
        min-width: 12rem;
        max-width: 40rem;
        resize: horizontal;
        max-height: 80vh;
        overflow: auto;
      }
      .side > .panel-title:first-child {
        margin-top: 0;
      }
      .panel-title {
        font-size: 0.85rem;
        margin: var(--space-md) 0 var(--space-xs, 0.25rem);
      }
      .main {
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .tabs {
        display: flex;
        gap: var(--space-xs, 0.25rem);
        flex-wrap: wrap;
      }
      .tab {
        box-sizing: border-box;
        display: inline-flex;
        align-items: center;
        gap: var(--space-xs, 0.25rem);
        height: 2rem;
        padding: 0 var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface, #fff);
        font-size: 0.85rem;
        max-width: 14rem;
      }
      .tab button {
        background: none;
        border: 0;
        padding: 0;
        cursor: pointer;
        font: inherit;
        color: inherit;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .tab .close {
        flex: none;
        color: var(--color-text-muted, #6b7280);
      }
      .tab.active {
        border-color: var(--color-primary, #1d4ed8);
        box-shadow: inset 0 -0.15rem 0 var(--color-primary, #1d4ed8);
        font-weight: 600;
      }
      .tools {
        display: inline-flex;
        align-items: center;
        gap: var(--space-xs, 0.25rem);
        padding-left: var(--space-sm);
        margin-left: var(--space-xs, 0.25rem);
        border-left: thin solid var(--color-border, #d0d4da);
      }
      button.tab.add {
        cursor: pointer;
        color: var(--color-primary, #1d4ed8);
        font: inherit;
        font-size: 0.85rem;
      }
      button.tab.add:hover {
        background: var(--color-primary-soft, #eff6ff);
      }
      .editor-wrap {
        height: 16rem;
      }
      .controls {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
        justify-content: space-between;
      }
      .group {
        display: inline-flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .target {
        display: inline-flex;
        gap: var(--space-xs, 0.25rem);
        align-items: center;
        margin-left: auto;
      }
      .reason {
        flex: 1 1 14rem;
      }
      .save-name {
        width: 12rem;
      }
      .txbar {
        display: flex;
        gap: var(--space-md);
        align-items: center;
        padding: var(--space-sm);
        background: var(--color-warning-soft, #fef3c7);
        border-radius: var(--radius-sm, 0.25rem);
      }
      .error-box {
        padding: var(--space-sm);
        border-left: thick solid var(--color-danger, #b91c1c);
        background: var(--color-danger-soft, #fee2e2);
      }
      .countdown {
        font-variant-numeric: tabular-nums;
        margin-right: var(--space-md);
      }
      .countdown.warn {
        color: var(--color-warning, #b45309);
        font-weight: 600;
      }
      .countdown.over {
        color: var(--color-danger, #b91c1c);
      }
      .list {
        list-style: none;
        margin: 0;
        padding: 0;
        font-size: 0.8rem;
      }
      .list li {
        display: flex;
        gap: var(--space-xs, 0.25rem);
        justify-content: space-between;
      }
      .history .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        max-width: 14rem;
        text-align: left;
      }
      .list .name {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        text-align: left;
        min-width: 0;
      }
      .view-switch {
        display: inline-flex;
        gap: var(--space-xs, 0.25rem);
      }
      .view-switch .on {
        background: var(--color-primary-soft, #eff6ff);
        border-color: var(--color-primary, #1d4ed8);
        font-weight: 600;
      }
      .folder {
        margin-top: var(--space-xs, 0.25rem);
        color: var(--color-text-muted, #6b7280);
        font-size: 0.75rem;
      }
      .star {
        flex: none;
        background: none;
        border: 0;
        padding: 0 var(--space-xs, 0.25rem);
        cursor: pointer;
        color: var(--color-text-muted, #9ca3af);
        font-size: 0.9rem;
      }
      .star.on {
        color: var(--color-warning, #d97706);
      }
      .badge-team {
        margin-left: var(--space-xs, 0.25rem);
        padding: 0 var(--space-xs, 0.25rem);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-info-soft, #eff6ff);
        color: var(--color-info-text, #1e3a8a);
        font-size: 0.7rem;
      }
      .save-folder {
        width: 9rem;
      }
      .saved-actions {
        display: inline-flex;
        gap: var(--space-xs, 0.25rem);
        flex: none;
      }
      .share {
        opacity: 0.4;
      }
      .share.on {
        opacity: 1;
      }
      .danger {
        color: var(--color-danger, #b91c1c);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
      }
      .notice,
      .warning,
      .error {
        margin: var(--space-xs, 0.25rem) 0;
      }
      .error {
        color: var(--color-danger);
      }
      @media (max-width: 64rem) {
        .layout {
          grid-template-columns: 1fr;
        }
      }
    `,
  ],
})
export class SqlConsolePageComponent implements OnInit, OnDestroy {
  private readonly api = inject(DbAccessApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly route = inject(ActivatedRoute);

  @ViewChildren(SqlEditorComponent) editors!: QueryList<SqlEditorComponent>;

  readonly form = new FormGroup({
    source: new FormControl<"replica" | "leader">("replica", { nonNullable: true }),
    reason: new FormControl<string>("", { nonNullable: true }),
    saveName: new FormControl<string>("", { nonNullable: true }),
    saveFolder: new FormControl<string>("", { nonNullable: true }),
  });

  grantId = "";
  grant: DbAccessGrant | null = null;
  catalog: DbAccessCatalog | null = null;
  schema: DbSchema | null = null;
  schemaLoading = false;
  sessionId: string | null = null;
  /** AI assistant panel (design 18.3). */
  aiOpen = false;
  aiMode: DbAiMode | null = null;
  tabs: ConsoleTab[] = [];
  activeId = 0;
  history: DbAccessAuditRecord[] = [];
  savedQueries: DbSavedQuery[] = [];
  transactionOpen = false;
  lastRowsAffected: number | null = null;
  running = false;
  busy = false;
  message = "";
  now = Date.now();
  private nextTabId = 1;
  private timer: ReturnType<typeof setInterval> | null = null;

  constructor() {
    this.addTab();
  }

  get active(): ConsoleTab | undefined {
    return this.tabs.find((tab) => tab.id === this.activeId);
  }

  get isRead(): boolean {
    return this.grant?.level === "read" || this.grant?.level === "read-unmasked";
  }

  get isWrite(): boolean {
    return this.grant?.level === "write" || this.grant?.level === "ddl";
  }

  get isDdl(): boolean {
    return this.grant?.level === "ddl";
  }

  get canExport(): boolean {
    return !!this.catalog?.exportEnabled && !!this.grant?.export;
  }

  get remainingMs(): number {
    return this.grant?.expiresAt ? Date.parse(this.grant.expiresAt) - this.now : 0;
  }

  get expired(): boolean {
    return !this.grant || this.grant.status !== "active" || this.remainingMs <= 0;
  }

  get endingSoon(): boolean {
    return !!this.grant && this.remainingMs <= WARN_BEFORE_END_MS;
  }

  get countdown(): string {
    return formatCountdown(this.remainingMs);
  }

  /** Friendly catalog name ("IdentityService"); the osdb_ name stays in the subtitle. */
  get pageTitle(): string {
    if (!this.grant) return "";
    const name = this.catalog?.databases.find((db) => db.id === this.grant!.databaseId)?.displayName;
    return name ? `${name}` : "";
  }

  get subtitle(): string {
    return this.grant ? `${this.grant.db} · ${this.grant.level}` : "";
  }

  /** Shortcut shown on the Run button (macOS uses ⌘). */
  get runShortcut(): string {
    return /Mac|iPhone|iPad/.test(globalThis.navigator?.platform ?? "") ? "⌘↵" : "Ctrl+Enter";
  }

  /** Where the last statement of a tab ran: the chosen replica/leader on read grants, the leader on write grants. */
  sourceLabel(tab: ConsoleTab): string {
    const leader = !this.isRead || tab.lastRequest?.source === "leader";
    return leader ? this.i18n.t("admin.dbAccessLeaderOnly", "Leader") : this.i18n.t("admin.dbAccessReplica", "Replica");
  }

  /**
   * Best-effort types for the result columns: a column name found in exactly one type among the tables the
   * statement reads (the gateway result carries names only). Unknown -> "".
   */
  columnTypes(tab: ConsoleTab): string[] {
    const columns = tab.result?.columns ?? [];
    if (!this.schema || !tab.lastStatement) return columns.map(() => "");
    const tables = tableRefs(tab.lastStatement.text)
      .map((ref) => findTable(this.schema, ref.table, ref.schema)?.table)
      .filter((table): table is NonNullable<typeof table> => !!table);
    return columns.map((name) => {
      const types = new Set(tables.flatMap((table) => table.columns.filter((c) => c.name === name).map((c) => c.type)));
      return types.size === 1 ? [...types][0] : "";
    });
  }

  get canRun(): boolean {
    if (this.busy || this.running || this.expired || this.active?.kind !== "sql") return false;
    if (!(this.active?.sql ?? "").trim()) return false;
    const value = this.form.getRawValue();
    return !(this.isRead && value.source === "leader" && value.reason.trim().length < LEADER_REASON_MIN_LENGTH);
  }

  get canSave(): boolean {
    const name = this.form.controls.saveName.value.trim();
    return !this.busy && !!this.grant && name.length > 0 && name.length <= 128 && !!(this.active?.sql ?? "").trim();
  }

  ngOnInit(): void {
    this.grantId = this.route.snapshot.paramMap.get("grantId") ?? "";
    this.api.catalog().subscribe({
      next: (catalog) => {
        this.catalog = catalog;
        this.cdr.markForCheck();
      },
    });
    this.api.grants("mine").subscribe({
      next: (grants) => {
        this.grant = grants.find((grant) => grant.id === this.grantId) ?? null;
        if (!this.grant) this.message = this.i18n.t("admin.dbAccessGrantMissing", "Grant not found.");
        else {
          this.loadSaved();
          this.loadHistory();
          if (!this.expired) this.openSessionAndSchema();
        }
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
    this.timer = setInterval(() => {
      this.now = Date.now();
      this.cdr.markForCheck();
    }, 1000);
  }

  ngOnDestroy(): void {
    if (this.timer) clearInterval(this.timer);
    // Closing rolls back an open transaction and revokes the Vault lease on the gateway.
    if (this.sessionId) this.api.closeSession(this.grantId, this.sessionId).subscribe({ error: () => undefined });
  }

  /** Section 17: warn before leaving with an open transaction. */
  @HostListener("window:beforeunload", ["$event"])
  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.transactionOpen) event.preventDefault();
  }

  // ── tabs ─────────────────────────────────────────────────────────────────

  addTab(sql = "", title?: string, savedQueryId: string | null = null): void {
    const id = this.nextTabId++;
    this.tabs = [
      ...this.tabs,
      {
        id, kind: "sql", tableRef: null, title: title ?? `Query ${id}`, sql, result: null, plan: null, advice: null, error: null,
        lastStatement: null, lastRequest: null, durationMs: null, savedQueryId, view: "table",
      },
    ];
    this.activeId = id;
  }

  activate(id: number): void {
    this.activeId = id;
  }

  closeTab(id: number): void {
    if (this.tabs.length <= 1) return;
    if (this.transactionOpen && !confirm(this.i18n.t("admin.dbAccessCloseWithTransaction", "A transaction is still open. Close this tab anyway?")))
      return;
    this.tabs = this.tabs.filter((tab) => tab.id !== id);
    if (this.activeId === id) this.activeId = this.tabs[this.tabs.length - 1].id;
  }

  get sqlTabs(): ConsoleTab[] {
    return this.tabs.filter((tab) => tab.kind === "sql");
  }

  /** Masked levels (all but read-unmasked): masked columns cannot be filtered or sorted in the table viewer. */
  get maskedLevel(): boolean {
    return this.grant?.level !== "read-unmasked";
  }

  /** Opens (or shows) one section 18 view tab. */
  openTool(kind: "performance" | "advisor" | "objects", key: string, fallback: string): void {
    const existing = this.tabs.find((tab) => tab.kind === kind);
    if (existing) {
      this.activeId = existing.id;
      return;
    }
    this.addTab("", this.i18n.t(key, fallback));
    this.tabs[this.tabs.length - 1].kind = kind;
  }

  readonly loadStats = (order: DbStatsOrder) =>
    this.ensureSession().pipe(switchMap((sessionId) => this.api.stats(this.grantId, sessionId, order)));

  readonly loadAdvisor = () => this.ensureSession().pipe(switchMap((sessionId) => this.api.advisor(this.grantId, sessionId)));

  readonly loadObjects = (type: DbObjectType) =>
    this.ensureSession().pipe(switchMap((sessionId) => this.api.objects(this.grantId, sessionId, type)));

  /** 18.6: hypothetical indexes for the current statement (HypoPG; never creates an index). */
  indexAdvice(): void {
    const tab = this.active;
    if (!tab || !this.canRun) return;
    const statement = this.target(tab);
    if (!statement) return;
    const request = this.buildRequest(statement);
    this.execute(tab, statement, request, (sessionId) => this.api.indexAdvisor(this.grantId, sessionId, request), (advice: DbIndexAdvice) => {
      tab.advice = advice;
      tab.plan = null;
    });
  }

  /** 18.2: one row edit on the console session (write/ddl); the transaction bar then offers commit/rollback. */
  readonly rowEdit = (body: DbRowEdit): Observable<{ rows_affected: number; notice: string | null }> =>
    this.ensureSession().pipe(switchMap((sessionId) => this.api.editRow(this.grantId, sessionId, body)));

  rowsEdited(rowsAffected: number): void {
    this.transactionOpen = true;
    this.lastRowsAffected = rowsAffected;
    this.cdr.markForCheck();
  }

  /** Opens the AI assistant on a mode, or closes it (null). */
  openAi(mode: DbAiMode | null): void {
    this.aiOpen = mode !== null;
    this.aiMode = mode;
    this.cdr.markForCheck();
  }

  /** The statement the editor would run, for "explain" and "fix". */
  get aiStatement(): string | null {
    const tab = this.active;
    return tab?.kind === "sql" ? (this.target(tab)?.text ?? null) : null;
  }

  /** AI request on the console session (opened on demand, like the table viewer). */
  readonly aiAsk = (request: DbAiRequest): Observable<DbAiResponse> =>
    this.ensureSession().pipe(switchMap((sessionId) => this.api.askAi(this.grantId, sessionId, request)));

  private ensureSession(): Observable<string> {
    return this.sessionId
      ? of(this.sessionId)
      : this.api.openSession(this.grantId).pipe(
          map((opened) => {
            this.sessionId = opened.session_id;
            this.loadSchema();
            return opened.session_id;
          }),
        );
  }

  /** Runs a table-viewer SELECT on the console session, with the chosen replica/leader. */
  readonly viewerRun = (sql: string): Observable<DbQueryResult> => {
    const request = this.buildRequest({ from: 0, to: sql.length, text: sql });
    return this.ensureSession().pipe(switchMap((sessionId) => this.api.query(this.grantId, sessionId, request)));
  };

  tableOf(tab: ConsoleTab): DbSchema["schemas"][number]["tables"][number] | null {
    if (!tab.tableRef || !this.schema) return null;
    return findTable(this.schema, tab.tableRef.table, tab.tableRef.schema)?.table ?? null;
  }

  /** Opens (or focuses) the read-only viewer of a table. */
  openTable(ref: { schema: string; table: string }): void {
    if (this.expired) return;
    const existing = this.tabs.find((tab) => tab.kind === "table" && tab.tableRef?.schema === ref.schema && tab.tableRef.table === ref.table);
    if (existing) {
      this.activeId = existing.id;
      return;
    }
    this.addTab("", ref.schema === "public" ? ref.table : `${ref.schema}.${ref.table}`);
    const tab = this.tabs[this.tabs.length - 1];
    tab.kind = "table";
    tab.tableRef = ref;
  }

  openDiagram(): void {
    const existing = this.tabs.find((tab) => tab.kind === "erd");
    if (existing) {
      this.activeId = existing.id;
      return;
    }
    this.addTab("", this.i18n.t("admin.dbAccessDiagramShort", "Diagram"));
    this.tabs[this.tabs.length - 1].kind = "erd";
  }

  /** Whether a diagram or history tab is already open (its tool button is then hidden; the tab is the way back). */
  hasTab(kind: ConsoleTab["kind"]): boolean {
    return this.tabs.some((tab) => tab.kind === kind);
  }

  openHistory(): void {
    const existing = this.tabs.find((tab) => tab.kind === "history");
    if (existing) {
      this.activeId = existing.id;
      return;
    }
    this.addTab("", this.i18n.t("admin.dbAccessHistory", "My history"));
    this.tabs[this.tabs.length - 1].kind = "history";
  }

  /** A statement from history opens in a new editor tab (its values are $n placeholders to fill in). */
  openStatement(sql: string): void {
    if (sql.trim()) this.addTab(sql);
  }

  private editorFor(tab: ConsoleTab | undefined): SqlEditorComponent | undefined {
    if (!tab || tab.kind !== "sql" || !this.editors) return undefined;
    return this.editors.toArray()[this.sqlTabs.indexOf(tab)];
  }

  // ── schema, history, saved ───────────────────────────────────────────────

  loadSchema(refresh = false): void {
    if (!this.sessionId) return;
    this.schemaLoading = true;
    this.api.schema(this.grantId, this.sessionId, refresh).subscribe({
      next: (schema) => {
        // Contract 16.2 fields can be null (e.g. row_estimate for never-analyzed tables): normalize once here.
        this.schema = normalizeSchema(schema);
        this.schemaLoading = false;
        this.cdr.markForCheck();
      },
      error: () => {
        // The console still works without the schema (no completion, empty tree).
        this.schemaLoading = false;
        this.cdr.markForCheck();
      },
    });
  }

  loadHistory(): void {
    if (!this.grant) return;
    this.api.audit({ mine: true, db: this.grant.db, take: 100 }).subscribe({
      next: (records) => {
        this.history = records.filter((record) => !!record.statementNormalized);
        this.cdr.markForCheck();
      },
    });
  }

  loadSaved(): void {
    if (!this.grant) return;
    this.api.savedQueries(this.grant.db).subscribe({
      next: (queries) => {
        this.savedQueries = sortSnippets(queries);
        this.cdr.markForCheck();
      },
    });
  }

  openSaved(query: DbSavedQuery): void {
    // A query someone else shared opens as a copy: saving it makes the user's own query.
    this.addTab(query.sql, query.name, query.mine ? query.id : null);
    this.form.controls.saveName.setValue(query.name);
  }

  saveQuery(): void {
    const tab = this.active;
    if (!this.canSave || !tab || !this.grant) return;
    const body = {
      db: this.grant.db,
      name: this.form.controls.saveName.value.trim(),
      sql: tab.sql,
      folder: this.form.controls.saveFolder.value.trim() || null,
    };
    const existing = this.savedQueries.find((query) => query.mine && query.name === body.name);
    const request = existing ? this.api.updateSavedQuery(existing.id, body) : this.api.saveQuery(body);
    this.busy = true;
    request.subscribe({
      next: (saved) => {
        this.busy = false;
        tab.title = saved.name;
        tab.savedQueryId = saved.id;
        this.loadSaved();
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  /**
   * Sharing gives the full text (values included) to everyone who holds an active grant on this database, so the
   * user confirms it first. Stopping needs no confirmation.
   */
  /** Records the PNG export (audit) first, then saves the file; a refused audit means no file. */
  saveChart(chart: ChartExport): void {
    if (!this.grant || !this.canExport) return;
    const { blob, ...body } = chart;
    this.api.recordChartExport(this.grantId, body).subscribe({
      next: () => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = `${this.grant?.db ?? "chart"}-${chart.chartType}.png`;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  toggleFavorite(query: DbSavedQuery): void {
    this.api.favoriteSavedQuery(query.id, !query.favorite).subscribe({
      next: () => this.loadSaved(),
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  toggleShare(query: DbSavedQuery): void {
    if (!query.mine) return;
    if (
      !query.shared &&
      !confirm(
        this.i18n.t(
          "admin.dbAccessShareWarning",
          "Share the full text of this query, including any values in it (emails, IDs…), with everyone who currently holds access to this database? The share is audited.",
        ),
      )
    )
      return;
    this.api.shareSavedQuery(query.id, !query.shared).subscribe({
      next: () => this.loadSaved(),
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  deleteSaved(query: DbSavedQuery): void {
    this.api.deleteSavedQuery(query.id).subscribe({ next: () => this.loadSaved(), error: (error: HttpErrorResponse) => this.fail(error) });
  }

  insertText(text: string): void {
    this.editorFor(this.active)?.insert(text);
  }

  selectTop(qualified: string): void {
    this.addTab(`SELECT *\nFROM ${qualified}\nLIMIT 100;`, qualified);
    this.cdr.markForCheck();
    setTimeout(() => this.run(), 0);
  }

  format(): void {
    this.editorFor(this.active)?.format();
  }

  // ── statements ───────────────────────────────────────────────────────────

  private buildRequest(statement: Statement): DbQueryRequest {
    const value = this.form.getRawValue();
    const request: DbQueryRequest = { sql: statement.text };
    if (this.isRead) {
      request.source = value.source;
      if (value.source === "leader") request.reason = value.reason.trim();
    }
    return request;
  }

  private target(tab: ConsoleTab): Statement | null {
    const editor = this.editorFor(tab);
    const fromEditor = editor?.runTarget();
    if (fromEditor) return fromEditor;
    const text = tab.sql.trim();
    return text ? { from: tab.sql.indexOf(text), to: tab.sql.indexOf(text) + text.length, text } : null;
  }

  run(): void {
    const tab = this.active;
    if (!tab || !this.canRun) return;
    const statement = this.target(tab);
    if (!statement) return;
    const request = this.buildRequest(statement);
    this.execute(tab, statement, request, (sessionId) => this.api.query(this.grantId, sessionId, request), (result: DbQueryResult) => {
      tab.result = result;
      tab.plan = null;
      tab.advice = null;
      if (this.isWrite && result.rows_affected !== null) {
        this.transactionOpen = true;
        this.lastRowsAffected = result.rows_affected;
      }
    });
  }

  explain(): void {
    const tab = this.active;
    if (!tab || !this.canRun) return;
    const statement = this.target(tab);
    if (!statement) return;
    const request = this.buildRequest(statement);
    this.execute(tab, statement, request, (sessionId) => this.api.explain(this.grantId, sessionId, request), (result: { plan: unknown }) => {
      tab.plan = flattenPlan(result.plan, this.schema);
      tab.advice = null;
    });
  }

  canLoadMore(tab: ConsoleTab): boolean {
    return !!tab.result?.truncated && !!tab.lastRequest && nextOffset(tab.result.rows.length) !== null && tab.result.rows.length < MAX_ROWS;
  }

  loadMore(): void {
    const tab = this.active;
    if (!tab?.result || !tab.lastRequest || !tab.lastStatement || !this.canLoadMore(tab)) return;
    const offset = nextOffset(tab.result.rows.length)!;
    const request = { ...tab.lastRequest, offset };
    const previous = tab.result;
    this.execute(tab, tab.lastStatement, request, (sessionId) => this.api.query(this.grantId, sessionId, request), (page: DbQueryResult) => {
      tab.result = { ...page, rows: [...previous.rows.slice(0, offset), ...page.rows] };
    });
  }

  cancel(): void {
    if (!this.sessionId || !this.running) return;
    this.api.cancel(this.grantId, this.sessionId).subscribe({
      next: (response) => {
        // 16.2: the gateway only cancels this session's own backend; behind a load-balanced replica port
        // it may not reach it, and then the statement runs on until it ends or hits the 30 s timeout.
        if (!response?.cancelled) {
          this.message = this.i18n.t(
            "admin.dbAccessCancelFailed",
            "The statement could not be stopped; it ends on its own within the 30-second limit.",
          );
          this.cdr.markForCheck();
        }
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  commit(): void {
    this.finishTransaction(true);
  }

  rollback(): void {
    this.finishTransaction(false);
  }

  exportCsv(): void {
    const tab = this.active;
    if (!tab || !this.canRun || !this.canExport) return;
    const statement = this.target(tab);
    if (!statement) return;
    this.busy = true;
    this.withSession((sessionId) =>
      this.api.export(this.grantId, sessionId, statement.text).subscribe({
        next: (response) => {
          this.busy = false;
          const blob = response.body;
          if (blob) {
            const url = URL.createObjectURL(blob);
            const link = document.createElement("a");
            link.href = url;
            link.download = `${this.grant?.db ?? "export"}.csv`;
            link.click();
            URL.revokeObjectURL(url);
          }
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => this.fail(error),
      }),
    );
  }

  private execute<T>(
    tab: ConsoleTab,
    statement: Statement,
    request: DbQueryRequest,
    call: (sessionId: string) => Observable<T>,
    done: (result: T) => void,
  ): void {
    this.message = "";
    tab.error = null;
    this.editorFor(tab)?.clearError();
    this.running = true;
    const started = performance.now();
    this.withSession((sessionId) =>
      call(sessionId).subscribe({
        next: (result) => {
          this.running = false;
          tab.lastStatement = statement;
          tab.lastRequest = { ...request, offset: undefined };
          tab.durationMs = Math.round(performance.now() - started);
          done(result);
          this.loadHistory();
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.running = false;
          this.statementFailed(tab, statement, error);
        },
      }),
    );
  }

  private statementFailed(tab: ConsoleTab, statement: Statement, error: HttpErrorResponse): void {
    const body = error.error as DbStatementError | null;
    if (body?.error && error.status === 422) {
      tab.error = body;
      tab.plan = null;
      tab.advice = null;
      const offset = errorOffset(statement, body.position);
      if (offset !== null) this.editorFor(tab)?.showError(offset, body.message);
      this.loadHistory();
      this.cdr.markForCheck();
      return;
    }
    this.fail(error);
  }

  private finishTransaction(commit: boolean): void {
    if (!this.sessionId || !this.transactionOpen) return;
    this.busy = true;
    this.message = "";
    const request = commit ? this.api.commit(this.grantId, this.sessionId) : this.api.rollback(this.grantId, this.sessionId);
    request.subscribe({
      next: () => {
        this.busy = false;
        this.transactionOpen = false;
        this.lastRowsAffected = null;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  private openSessionAndSchema(): void {
    this.withSession(() => {
      this.loadSchema();
      this.cdr.markForCheck();
    });
  }

  private withSession(call: (sessionId: string) => void): void {
    if (this.sessionId) {
      call(this.sessionId);
      return;
    }
    this.api.openSession(this.grantId).subscribe({
      next: (session) => {
        this.sessionId = session.session_id;
        call(session.session_id);
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  private fail(error: HttpErrorResponse): void {
    this.busy = false;
    this.running = false;
    const body = error.error as (Partial<DbStatementError> & { errorCode?: string; detail?: string }) | null;
    // A closed or unknown gateway session: open a new one on the next run (an open transaction is gone).
    if ((error.status === 404 || error.status === 403) && body?.error) {
      this.sessionId = null;
      this.transactionOpen = false;
    }
    const extension = missingExtension(error);
    this.message = extension
      ? `${this.i18n.t("admin.dbAccessExtensionMissing", "This view needs a database extension that is not installed yet")}: ${extension}`
      : describeConsoleError(error, (key, fallback) => this.i18n.t(key, fallback));
    this.cdr.markForCheck();
  }
}
