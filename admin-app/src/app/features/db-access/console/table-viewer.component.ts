import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { describeConsoleError } from "./console-errors";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject } from "@angular/core";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbQueryResult, DbRowEdit, DbStatementError } from "../../../core/services/db-access-api.service";
import { RowEditBlock, buildRowEdit, cellText, editableColumns, rowEditBlock } from "./row-edit";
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

    @if (edit) {
      <div class="bar">
        @if (editBlock) {
          <span class="muted">✎ {{ blockKey | hhTranslate: blockText }}</span>
        } @else {
          <label>
            <input type="checkbox" [checked]="editing" (change)="setEditing($any($event.target).checked)" />
            {{ "admin.dbAccessEditRows" | hhTranslate: "Edit rows" }}
          </label>
          @if (editing) {
            <button type="button" class="link" (click)="startInsert()" [disabled]="busy">+ {{ "admin.dbAccessAddRow" | hhTranslate: "Add row" }}</button>
            <span class="muted">{{ "admin.dbAccessEditTransaction" | hhTranslate: "Changes run in the open transaction: commit or roll back below." }}</span>
          }
        }
      </div>
    }

    @if (notice) {
      <div class="banner warning" role="status">{{ notice }}</div>
    }

    @if (draft) {
      <form class="row-form" (submit)="$event.preventDefault(); saveDraft()">
        <strong>{{ rowOp === "insert" ? ("admin.dbAccessAddRow" | hhTranslate: "Add row") : ("admin.dbAccessEditRow" | hhTranslate: "Edit row") }}</strong>
        @for (c of table.columns; track c.name) {
          <div class="field">
            <span class="mono">{{ c.name }} <span class="muted">{{ c.masked ? "🔒" : c.type }}{{ c.pk ? " · PK" : "" }}</span></span>
            @if (isEditable(c.name)) {
              <span class="value">
                <input
                  [value]="draft[c.name] ?? ''"
                  [disabled]="draft[c.name] === null"
                  (input)="draft[c.name] = $any($event.target).value"
                  maxlength="10000"
                  [attr.aria-label]="c.name"
                />
                <label class="null">
                  <input type="checkbox" [checked]="draft[c.name] === null" (change)="toggleNull(c.name, $any($event.target).checked)" />
                  NULL
                </label>
              </span>
            } @else {
              <span class="muted mono">{{ c.masked ? ("admin.dbAccessMaskedReadOnly" | hhTranslate: "masked, not editable") : (draft[c.name] ?? "NULL") }}</span>
            }
          </div>
        }
        <span class="bar">
          <button type="submit" class="link" [disabled]="busy">{{ "admin.save" | hhTranslate: "Save" }}</button>
          <button type="button" class="link" (click)="draft = null">{{ "admin.cancel" | hhTranslate: "Cancel" }}</button>
        </span>
      </form>
    }

    @if (result && editing && !editBlock) {
      <div class="edit-grid">
        <table>
          <thead>
            <tr>
              <th scope="col"><span class="sr-only">{{ "admin.actions" | hhTranslate: "Actions" }}</span></th>
              @for (name of result.columns; track $index) {
                <th scope="col">{{ name }}</th>
              }
            </tr>
          </thead>
          <tbody>
            @for (row of rows; track $index) {
              <tr>
                <td class="nowrap">
                  <button type="button" class="link" (click)="startUpdate(row)" [disabled]="busy" [attr.aria-label]="'admin.dbAccessEditRow' | hhTranslate: 'Edit row'">✎</button>
                  <button type="button" class="link danger" (click)="deleteRow(row)" [disabled]="busy" [attr.aria-label]="'admin.delete' | hhTranslate: 'Delete'">🗑</button>
                </td>
                @for (value of row; track $index) {
                  <td class="mono">{{ value === null ? "NULL" : value }}</td>
                }
              </tr>
            }
          </tbody>
        </table>
      </div>
    } @else if (result) {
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
      .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .row-form {
        display: grid;
        grid-template-columns: minmax(10rem, max-content) 1fr;
        gap: var(--space-xs, 0.25rem) var(--space-sm);
        padding: var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
      }
      .row-form > strong,
      .row-form > .bar {
        grid-column: 1 / -1;
      }
      .field {
        display: contents;
      }
      .value {
        display: flex;
        gap: var(--space-sm);
        align-items: center;
      }
      .value > input {
        flex: 1;
      }
      .null {
        font-size: 0.8rem;
        white-space: nowrap;
      }
      .edit-grid {
        overflow: auto;
        max-height: 32rem;
      }
      .edit-grid table {
        border-collapse: collapse;
        font-size: 0.8rem;
      }
      .edit-grid th,
      .edit-grid td {
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        text-align: left;
        white-space: nowrap;
        max-width: 24rem;
        overflow: hidden;
        text-overflow: ellipsis;
      }
      .nowrap {
        white-space: nowrap;
      }
      .link.danger {
        color: var(--color-danger, #b91c1c);
      }
      .sr-only {
        position: absolute;
        width: thin;
        height: thin;
        overflow: hidden;
        clip: rect(0 0 0 0);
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
  /** Grant level: the table editor (design 18.2) is for write and ddl grants only. */
  @Input() level: string | undefined;
  /** Sends one row edit on the console session; absent = no editor. */
  @Input() edit: ((body: DbRowEdit) => Observable<{ rows_affected: number; notice: string | null }>) | null = null;
  /** A row edit ran in the session transaction (rows affected). */
  @Output() readonly edited = new EventEmitter<number>();

  editing = false;
  busy = false;
  notice: string | null = null;
  draft: Record<string, string | null> | null = null;
  rowOp: "insert" | "update" = "insert";
  private draftRow: unknown[] | null = null;

  get editBlock(): RowEditBlock {
    return rowEditBlock(this.table, this.level);
  }

  get blockKey(): string {
    return `admin.dbAccessEditBlock_${this.editBlock}`;
  }

  get blockText(): string {
    switch (this.editBlock) {
      case "level":
        return "Editing rows needs a write or ddl grant.";
      case "kind":
        return "Views cannot be edited here.";
      case "no_pk":
        return "This table has no primary key, so rows cannot be edited here.";
      default:
        return "The primary key is masked, so this table is read-only.";
    }
  }

  isEditable(column: string): boolean {
    return editableColumns(this.table, this.rowOp).includes(column);
  }

  setEditing(on: boolean): void {
    this.editing = on;
    this.draft = null;
    this.notice = null;
  }

  startInsert(): void {
    this.rowOp = "insert";
    this.draftRow = null;
    this.draft = Object.fromEntries(this.table.columns.filter((c) => !c.masked).map((c) => [c.name, ""]));
    this.notice = null;
  }

  startUpdate(row: unknown[]): void {
    if (!this.result) return;
    const columns = this.result.columns;
    this.rowOp = "update";
    this.draftRow = row;
    this.draft = Object.fromEntries(columns.map((name, i) => [name, cellText(row[i])]));
    this.notice = null;
  }

  toggleNull(column: string, isNull: boolean): void {
    if (!this.draft) return;
    this.draft[column] = isNull ? null : "";
  }

  saveDraft(): void {
    if (!this.draft || !this.result) return;
    const body = buildRowEdit(this.schemaName, this.table, this.rowOp,
      this.draftRow ? { columns: this.result.columns, row: this.draftRow } : null, this.draft);
    if (!body) {
      this.notice = this.rowOp === "insert" ? "Enter at least one value." : "Nothing changed.";
      return;
    }
    this.send(body);
  }

  deleteRow(row: unknown[]): void {
    if (!this.result) return;
    const body = buildRowEdit(this.schemaName, this.table, "delete", { columns: this.result.columns, row }, {});
    if (!body) {
      this.notice = "The primary key is not in the result, so this row cannot be deleted.";
      return;
    }
    if (!confirm(`Delete the row ${JSON.stringify(body.key)} from ${this.schemaName}.${this.table.name}? It runs in the open transaction.`)) return;
    this.send(body);
  }

  private send(body: DbRowEdit): void {
    if (!this.edit) return;
    this.busy = true;
    this.error = null;
    this.edit(body).subscribe({
      next: (response) => {
        this.busy = false;
        this.draft = null;
        this.notice = response.notice ?? `${response.rows_affected} row(s) affected.`;
        this.edited.emit(response.rows_affected);
        this.load(this.page);
      },
      error: (error: HttpErrorResponse) => {
        this.busy = false;
        const failure = error.error as (DbStatementError & { notice?: string }) | null;
        if (error.status === 409 && failure?.error === "row_count_mismatch") {
          this.notice = failure.notice ?? failure.message;
        } else {
          this.error = failure?.error && failure.message
            ? failure
            : { error: "request_failed", message: describeConsoleError(error, (_key, fallback) => fallback) };
        }
        this.cdr.markForCheck();
      },
    });
  }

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
