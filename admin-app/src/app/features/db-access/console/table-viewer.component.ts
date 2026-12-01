import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { describeConsoleError } from "./console-errors";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, Input, OnChanges, SimpleChanges, inject } from "@angular/core";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbQueryResult, DbStatementError } from "../../../core/services/db-access-api.service";
import { ResultGridComponent } from "./result-grid.component";
import { DbSchemaTable } from "./sql-text";
import {
  ColumnFilter,
  FILTER_OPS,
  FilterOp,
  TableQueryError,
  VIEWER_MAX_PAGES,
  VIEWER_PAGE_SIZE,
  buildTableQuery,
  canFilterColumn,
} from "./table-query";

/**
 * Read-only table viewer (Supabase-like, item 1): rows of one table with filters, a sort and bounded pages,
 * without writing SQL. The SELECT goes through the normal console query call, so the gateway still checks,
 * limits, masks (the 26+ column labels) and audits it; masked columns cannot be filtered or sorted on
 * masked levels.
 */
@Component({
  selector: "app-table-viewer",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe, ResultGridComponent],
  template: `
    <div class="bar">
      <strong>{{ schemaName }}.{{ table.name }}</strong>
      <span class="muted">~{{ table.row_estimate === null || table.row_estimate < 0 ? "—" : table.row_estimate }} {{ "admin.dbAccessRowsLabel" | hhTranslate: "rows" }}</span>
      <label>
        {{ "admin.dbAccessSortBy" | hhTranslate: "Sort by" }}
        <select [value]="sortColumn" (change)="setSort($any($event.target).value, sortDirection)">
          <option value="">{{ "admin.dbAccessPrimaryKey" | hhTranslate: "primary key" }}</option>
          @for (c of filterableColumns; track c) {
            <option [value]="c">{{ c }}</option>
          }
        </select>
      </label>
      <select [value]="sortDirection" (change)="setSort(sortColumn, $any($event.target).value)" [attr.aria-label]="'admin.dbAccessSortDirection' | hhTranslate: 'Sort direction'">
        <option value="asc">↑ asc</option>
        <option value="desc">↓ desc</option>
      </select>
      <button type="button" class="link" (click)="load(0)" [disabled]="loading">{{ "admin.refresh" | hhTranslate: "Refresh" }}</button>
    </div>

    <div class="filters">
      @for (filter of filters; track $index) {
        <span class="chip">
          {{ filter.column }} {{ opLabel(filter.op) }} {{ needsValue(filter.op) ? '"' + filter.value + '"' : "" }}
          <button type="button" class="link" (click)="removeFilter($index)" [attr.aria-label]="'admin.dbAccessRemoveFilter' | hhTranslate: 'Remove filter'">✕</button>
        </span>
      }
      <select [value]="draftColumn" (change)="draftColumn = $any($event.target).value" [attr.aria-label]="'admin.dbAccessColumn' | hhTranslate: 'Column'">
        @for (c of filterableColumns; track c) {
          <option [value]="c">{{ c }}</option>
        }
      </select>
      <select [value]="draftOp" (change)="draftOp = $any($event.target).value" [attr.aria-label]="'admin.dbAccessFilterOp' | hhTranslate: 'Condition'">
        @for (item of ops; track item.op) {
          <option [value]="item.op">{{ item.label }}</option>
        }
      </select>
      @if (needsValue(draftOp)) {
        <input
          [value]="draftValue"
          (input)="draftValue = $any($event.target).value"
          (keydown.enter)="addFilter()"
          maxlength="500"
          [placeholder]="'admin.dbAccessFilterValue' | hhTranslate: 'Value'"
          [attr.aria-label]="'admin.dbAccessFilterValue' | hhTranslate: 'Value'"
        />
      }
      <button type="button" class="link" (click)="addFilter()" [disabled]="!draftColumn">{{ "admin.dbAccessAddFilter" | hhTranslate: "Add filter" }}</button>
      @if (maskedColumns.length && maskedLevel) {
        <span class="muted masked-note" [title]="maskedColumns.join(', ')">
          🔒 {{ maskedColumns.length }} {{ "admin.dbAccessMaskedColumnsCount" | hhTranslate: "masked columns (no filter or sort)" }}
        </span>
      }
    </div>

    @if (error) {
      <div class="error-box" role="alert">
        <strong>{{ error.sqlstate ? "[" + error.sqlstate + "] " : "" }}{{ error.message }}</strong>
        @if (error.hint) {
          <div class="muted">{{ error.hint }}</div>
        }
      </div>
    }

    @if (result) {
      <app-result-grid [columns]="result.columns" [rows]="rows" [types]="types" />
    }

    <div class="pager">
      <button type="button" class="link" (click)="load(page - 1)" [disabled]="loading || page === 0">‹ {{ "admin.previous" | hhTranslate: "Previous" }}</button>
      <span>{{ "admin.dbAccessPage" | hhTranslate: "Page" }} {{ page + 1 }}</span>
      <button type="button" class="link" (click)="load(page + 1)" [disabled]="loading || !hasNext">{{ "admin.next" | hhTranslate: "Next" }} ›</button>
      @if (loading) {
        <span class="muted">{{ "admin.loading" | hhTranslate: "Loading…" }}</span>
      }
      @if (!hasNext && page === maxPages - 1) {
        <span class="muted">{{ "admin.dbAccessPageLimit" | hhTranslate: "Page limit reached; narrow the filters." }}</span>
      }
    </div>
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .bar,
      .filters,
      .pager {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .chip {
        display: inline-flex;
        gap: var(--space-xs, 0.25rem);
        align-items: center;
        padding: 0 var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-pill, 999rem);
        font-family: var(--font-mono, ui-monospace, monospace);
        font-size: 0.8rem;
      }
      .error-box {
        padding: var(--space-sm);
        border-left: thick solid var(--color-danger, #b91c1c);
        background: var(--color-danger-soft, #fee2e2);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
    `,
  ],
})
export class TableViewerComponent implements OnChanges {
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) schemaName!: string;
  @Input({ required: true }) table!: DbSchemaTable;
  /** True on read and write levels (everything but read-unmasked): masked columns are not filterable. */
  @Input() maskedLevel = true;
  /** Runs one SELECT through the console session (replica/leader as chosen in the console). */
  @Input({ required: true }) run!: (sql: string) => Observable<DbQueryResult>;

  readonly ops = FILTER_OPS;
  readonly maxPages = VIEWER_MAX_PAGES;
  filters: ColumnFilter[] = [];
  draftColumn = "";
  draftOp: FilterOp = "eq";
  draftValue = "";
  sortColumn = "";
  sortDirection: "asc" | "desc" = "asc";
  page = 0;
  result: DbQueryResult | null = null;
  rows: unknown[][] = [];
  hasNext = false;
  loading = false;
  error: DbStatementError | null = null;
  lastSql = "";

  get filterableColumns(): string[] {
    return this.table.columns.filter((c) => canFilterColumn(this.table, c.name, this.maskedLevel)).map((c) => c.name);
  }

  get maskedColumns(): string[] {
    return this.table.columns.filter((c) => c.masked).map((c) => c.name);
  }

  get types(): string[] {
    return (this.result?.columns ?? []).map((name) => this.table.columns.find((c) => c.name === name)?.type ?? "");
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes["table"] || changes["schemaName"]) {
      this.filters = [];
      this.sortColumn = "";
      this.draftColumn = this.filterableColumns[0] ?? "";
      this.load(0);
    }
  }

  opLabel(op: FilterOp): string {
    return FILTER_OPS.find((item) => item.op === op)?.label ?? op;
  }

  needsValue(op: FilterOp): boolean {
    return FILTER_OPS.find((item) => item.op === op)?.needsValue ?? true;
  }

  addFilter(): void {
    if (!this.draftColumn) return;
    this.filters = [...this.filters, { column: this.draftColumn, op: this.draftOp, value: this.needsValue(this.draftOp) ? this.draftValue : "" }];
    this.draftValue = "";
    this.load(0);
  }

  removeFilter(index: number): void {
    this.filters = this.filters.filter((_, i) => i !== index);
    this.load(0);
  }

  setSort(column: string, direction: "asc" | "desc"): void {
    this.sortColumn = column;
    this.sortDirection = direction === "desc" ? "desc" : "asc";
    this.load(0);
  }

  load(page: number): void {
    if (page < 0 || page >= VIEWER_MAX_PAGES) return;
    let sql: string;
    try {
      sql = buildTableQuery({
        schema: this.schemaName,
        table: this.table,
        filters: this.filters,
        sort: this.sortColumn ? { column: this.sortColumn, direction: this.sortDirection } : null,
        page,
        maskedLevel: this.maskedLevel,
      });
    } catch (error) {
      this.error = { error: "invalid_filter", message: error instanceof TableQueryError ? error.message : "Invalid filter." };
      this.cdr.markForCheck();
      return;
    }
    this.loading = true;
    this.error = null;
    this.lastSql = sql;
    this.run(sql).subscribe({
      next: (result) => {
        this.loading = false;
        this.page = page;
        this.result = result;
        // One extra row was asked for to know whether there is a next page.
        this.hasNext = result.rows.length > VIEWER_PAGE_SIZE && page + 1 < VIEWER_MAX_PAGES;
        this.rows = result.rows.slice(0, VIEWER_PAGE_SIZE);
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.loading = false;
        const body = error.error as DbStatementError | null;
        this.error = body?.error && body.message
          ? body
          : { error: "request_failed", message: describeConsoleError(error, (_key, fallback) => fallback) };
        this.cdr.markForCheck();
      },
    });
  }
}
