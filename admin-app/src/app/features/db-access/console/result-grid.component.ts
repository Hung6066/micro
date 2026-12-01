import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnChanges, OnDestroy, Output, SimpleChanges, inject } from "@angular/core";
import { ScrollingModule } from "@angular/cdk/scrolling";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { toTsv } from "./sql-text";

export const ROW_HEIGHT = 28;
export const COLUMN_WIDTH = 180;
export const MIN_COLUMN_WIDTH = 48;
export const MAX_COLUMN_WIDTH = 1200;
export const ROW_NUMBER_WIDTH = 48;

interface CellPoint {
  row: number;
  col: number;
}

/** The cell whose full value is shown in the detail panel. */
export interface CellDetail {
  row: number;
  column: string;
  value: unknown;
  text: string;
}

/** Display text of a cell; `null` is shown as a distinct NULL marker by the template. */
export function cellText(value: unknown): string {
  if (value === null || value === undefined) return "NULL";
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

/** Full value for the detail panel: JSON pretty-printed, everything else as text. */
export function cellFullText(value: unknown): string {
  if (value === null || value === undefined) return "NULL";
  if (typeof value === "object") return JSON.stringify(value, null, 2);
  return String(value);
}

/** Sorts rows by one column: NULL last, numbers numerically, everything else by locale. */
export function sortRows(rows: unknown[][], column: number, direction: 1 | -1): unknown[][] {
  return [...rows].sort((a, b) => {
    const x = a[column];
    const y = b[column];
    if (x === null || x === undefined) return y === null || y === undefined ? 0 : 1;
    if (y === null || y === undefined) return -1;
    if (typeof x === "number" && typeof y === "number") return (x - y) * direction;
    return cellText(x).localeCompare(cellText(y), undefined, { numeric: true }) * direction;
  });
}

/** Starting width per column: wider for long sample values, within bounds. */
export function initialWidths(columns: string[], rows: unknown[][]): number[] {
  return columns.map((name, col) => {
    const sample = rows.slice(0, 50).reduce((max, row) => Math.max(max, cellText(row[col]).length), name.length);
    return Math.max(MIN_COLUMN_WIDTH + 32, Math.min(Math.round(sample * 7.5) + 24, 360));
  });
}

/**
 * Virtualized result grid (design 17): client-side sort and filter, row numbers, resizable columns (drag the
 * header edge), first data column pinned, cell range selection and copy as TSV, and a detail panel with the
 * full value of a cell (double-click or Enter). NULL is distinct from text; masked values arrive as •••.
 */
@Component({
  selector: "app-result-grid",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ScrollingModule, HisHopeTranslatePipe],
  template: `
    <div class="toolbar">
      <input
        type="search"
        [value]="filter"
        (input)="setFilter($any($event.target).value)"
        [placeholder]="'admin.dbAccessFilterRows' | hhTranslate: 'Filter rows'"
        [attr.aria-label]="'admin.dbAccessFilterRows' | hhTranslate: 'Filter rows'"
      />
      <span class="muted">{{ view.length }} / {{ rows.length }}</span>
      <button type="button" class="link" (click)="copyAll()">{{ "admin.dbAccessCopyTsv" | hhTranslate: "Copy all (TSV)" }}</button>
      @if (canLoadMore) {
        <button type="button" class="link" (click)="loadMore.emit()">{{ "admin.dbAccessLoadMore" | hhTranslate: "Load more" }}</button>
      }
      <span class="muted hint">{{ "admin.dbAccessGridHint" | hhTranslate: "Double-click a cell for its full value" }}</span>
    </div>
    <div class="grid" tabindex="0" (keydown)="onKey($event)" role="grid" [attr.aria-rowcount]="view.length + 1">
      <div class="header" role="row" [style.width.px]="totalWidth">
        <div class="cell head rownum" role="columnheader" [style.width.px]="rowNumberWidth">#</div>
        @for (column of columns; track $index) {
          <div
            role="columnheader"
            class="cell head"
            [class.pinned]="$index === 0"
            [style.left.px]="$index === 0 ? rowNumberWidth : null"
            [style.width.px]="widths[$index]"
            [attr.aria-sort]="sortColumn === $index ? (sortDirection === 1 ? 'ascending' : 'descending') : 'none'"
          >
            <button type="button" class="sort" (click)="sortBy($index)" [title]="column + (types[$index] ? ' · ' + types[$index] : '')">
              <span class="name">{{ column }}{{ sortColumn === $index ? (sortDirection === 1 ? " ▲" : " ▼") : "" }}</span>
              <span class="type">{{ types[$index] || " " }}</span>
            </button>
            <span
              class="resize"
              role="separator"
              aria-orientation="vertical"
              [attr.aria-label]="('admin.dbAccessResizeColumn' | hhTranslate: 'Resize column') + ' ' + column"
              (mousedown)="startResize($index, $event)"
              (dblclick)="autoSize($index)"
            ></span>
          </div>
        }
      </div>
      <cdk-virtual-scroll-viewport class="body" [itemSize]="rowHeight" [style.width.px]="totalWidth">
        <div *cdkVirtualFor="let row of view; let r = index" class="row" role="row" [style.height.px]="rowHeight">
          <div class="cell rownum" role="rowheader" [style.width.px]="rowNumberWidth" [style.height.px]="rowHeight" [style.line-height.px]="rowHeight - 1">
            {{ r + 1 }}
          </div>
          @for (value of row; track $index) {
            <div
              role="gridcell"
              class="cell"
              [class.pinned]="$index === 0"
              [style.left.px]="$index === 0 ? rowNumberWidth : null"
              [class.null]="value === null || value === undefined"
              [class.selected]="isSelected(r, $index)"
              [style.width.px]="widths[$index]"
              [style.height.px]="rowHeight"
              [style.line-height.px]="rowHeight - 1"
              (mousedown)="select(r, $index, $event)"
              (dblclick)="openDetail(r, $index)"
            >
              {{ text(value) }}
            </div>
          }
        </div>
      </cdk-virtual-scroll-viewport>
    </div>
    @if (detail) {
      <aside class="detail" role="dialog" [attr.aria-label]="detail.column">
        <div class="detail-head">
          <strong>{{ detail.column }}</strong>
          <span class="muted">{{ "admin.dbAccessRow" | hhTranslate: "row" }} {{ detail.row + 1 }}{{ detail.value === null || detail.value === undefined ? " · NULL" : " · " + detail.text.length + " chars" }}</span>
          <button type="button" class="link" (click)="copyDetail()">{{ copied ? ("admin.dbAccessCopied" | hhTranslate: "Copied") : ("admin.dbAccessCopy" | hhTranslate: "Copy") }}</button>
          <button type="button" class="link" (click)="closeDetail()" [attr.aria-label]="'admin.close' | hhTranslate: 'Close'">✕</button>
        </div>
        <pre class="detail-value" [class.null]="detail.value === null || detail.value === undefined">{{ detail.text }}</pre>
      </aside>
    }
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      :host {
        display: flex;
        flex-direction: column;
        min-height: 0;
      }
      .toolbar {
        display: flex;
        gap: var(--space-sm);
        align-items: center;
        margin-bottom: var(--space-xs, 0.25rem);
      }
      .hint {
        margin-left: auto;
      }
      .grid {
        overflow-x: auto;
        font-family: var(--font-mono, ui-monospace, monospace);
        font-size: 0.8rem;
        outline: none;
      }
      .header,
      .row {
        display: flex;
      }
      .body {
        height: 22rem;
      }
      .cell {
        flex: none;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        padding: 0 var(--space-xs, 0.25rem);
        border-right: thin solid var(--color-border, #e5e7eb);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        background: var(--color-surface, #fff);
        user-select: none;
        box-sizing: border-box;
      }
      /* Fixed header height: two lines (name, type) always fit and never push into the rows. */
      .header {
        position: relative;
        z-index: 3;
      }
      .header .cell {
        height: 2.75rem;
        line-height: 1.2;
        background: var(--color-surface-alt, #f9fafb);
      }
      .head {
        position: relative;
        padding: 0;
        font-weight: 600;
        line-height: 1.2;
      }
      .sort {
        display: flex;
        flex-direction: column;
        justify-content: center;
        width: 100%;
        height: 100%;
        padding: var(--space-xs, 0.25rem);
        background: none;
        border: 0;
        font: inherit;
        text-align: left;
        cursor: pointer;
        overflow: hidden;
      }
      .sort .name,
      .sort .type {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        max-width: 100%;
      }
      .sort .type {
        font-weight: 400;
        font-size: 0.7rem;
        color: var(--color-text-muted, #6b7280);
      }
      .resize {
        position: absolute;
        top: 0;
        right: 0;
        width: 0.4rem;
        height: 100%;
        cursor: col-resize;
      }
      .resize:hover {
        background: var(--color-primary-soft, #bfdbfe);
      }
      .rownum {
        position: sticky;
        left: 0;
        z-index: 2;
        text-align: right;
        color: var(--color-text-muted, #9ca3af);
        background: var(--color-surface-alt, #f9fafb);
      }
      .pinned {
        position: sticky;
        z-index: 1;
      }
      .null {
        color: var(--color-text-muted, #9ca3af);
        font-style: italic;
      }
      .selected {
        background: var(--color-primary-soft, #dbeafe);
      }
      .detail {
        margin-top: var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface, #fff);
      }
      .detail-head {
        display: flex;
        gap: var(--space-sm);
        align-items: center;
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        border-bottom: thin solid var(--color-border, #e5e7eb);
      }
      .detail-head .muted {
        flex: 1;
      }
      .detail-value {
        margin: 0;
        padding: var(--space-sm);
        max-height: 16rem;
        overflow: auto;
        white-space: pre-wrap;
        word-break: break-all;
        font-family: var(--font-mono, ui-monospace, monospace);
        font-size: 0.8rem;
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.75rem;
      }
    `,
  ],
})
export class ResultGridComponent implements OnChanges, OnDestroy {
  private readonly cdr = inject(ChangeDetectorRef);

  @Input() columns: string[] = [];
  @Input() rows: unknown[][] = [];
  /** Best-effort column types shown under the headers ("" when unknown). */
  @Input() types: string[] = [];
  @Input() canLoadMore = false;
  @Output() loadMore = new EventEmitter<void>();

  readonly rowHeight = ROW_HEIGHT;
  readonly rowNumberWidth = ROW_NUMBER_WIDTH;
  filter = "";
  sortColumn: number | null = null;
  sortDirection: 1 | -1 = 1;
  view: unknown[][] = [];
  widths: number[] = [];
  detail: CellDetail | null = null;
  copied = false;
  private anchor: CellPoint | null = null;
  private focus: CellPoint | null = null;
  private resizing: { col: number; startX: number; startWidth: number } | null = null;
  private readonly onMove = (event: MouseEvent) => this.resizeTo(event.clientX);
  private readonly onUp = () => this.stopResize();

  get totalWidth(): number {
    return ROW_NUMBER_WIDTH + (this.widths.length ? this.widths.reduce((a, b) => a + b, 0) : COLUMN_WIDTH);
  }

  ngOnChanges(changes: SimpleChanges): void {
    // New columns reset widths and selection; more rows of the same result keep them.
    const columnsChanged = !!changes["columns"] && JSON.stringify(changes["columns"].previousValue) !== JSON.stringify(this.columns);
    if (columnsChanged || this.widths.length !== this.columns.length) {
      this.widths = initialWidths(this.columns, this.rows);
      this.anchor = this.focus = null;
      this.detail = null;
      this.sortColumn = null;
    }
    this.refreshView();
  }

  ngOnDestroy(): void {
    this.stopResize();
  }

  text(value: unknown): string {
    return cellText(value);
  }

  setFilter(value: string): void {
    this.filter = value;
    this.refreshView();
  }

  sortBy(column: number): void {
    if (this.sortColumn === column) this.sortDirection = this.sortDirection === 1 ? -1 : 1;
    else {
      this.sortColumn = column;
      this.sortDirection = 1;
    }
    this.refreshView();
  }

  // ── column resize ──────────────────────────────────────────────────────

  startResize(col: number, event: MouseEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.resizing = { col, startX: event.clientX, startWidth: this.widths[col] ?? COLUMN_WIDTH };
    document.addEventListener("mousemove", this.onMove);
    document.addEventListener("mouseup", this.onUp);
  }

  resizeTo(clientX: number): void {
    if (!this.resizing) return;
    const width = Math.round(this.resizing.startWidth + clientX - this.resizing.startX);
    this.setWidth(this.resizing.col, width);
  }

  stopResize(): void {
    this.resizing = null;
    document.removeEventListener("mousemove", this.onMove);
    document.removeEventListener("mouseup", this.onUp);
  }

  setWidth(col: number, width: number): void {
    const next = [...this.widths];
    next[col] = Math.max(MIN_COLUMN_WIDTH, Math.min(MAX_COLUMN_WIDTH, width));
    this.widths = next;
    this.cdr.markForCheck();
  }

  /** Double-click on the resize edge: fit the longest value in the loaded rows. */
  autoSize(col: number): void {
    const longest = this.view.reduce((max, row) => Math.max(max, cellText(row[col]).length), (this.columns[col] ?? "").length);
    this.setWidth(col, Math.round(longest * 7.5) + 24);
  }

  // ── selection, detail, copy ────────────────────────────────────────────

  select(row: number, col: number, event: MouseEvent): void {
    if (event.shiftKey && this.anchor) this.focus = { row, col };
    else this.anchor = this.focus = { row, col };
  }

  isSelected(row: number, col: number): boolean {
    if (!this.anchor || !this.focus) return false;
    return (
      row >= Math.min(this.anchor.row, this.focus.row) &&
      row <= Math.max(this.anchor.row, this.focus.row) &&
      col >= Math.min(this.anchor.col, this.focus.col) &&
      col <= Math.max(this.anchor.col, this.focus.col)
    );
  }

  openDetail(row: number, col: number): void {
    const value = this.view[row]?.[col];
    this.detail = { row, column: this.columns[col] ?? "", value, text: cellFullText(value) };
    this.copied = false;
  }

  closeDetail(): void {
    this.detail = null;
  }

  copyDetail(): void {
    if (!this.detail) return;
    const text = this.detail.value === null || this.detail.value === undefined ? "" : this.detail.text;
    void navigator.clipboard?.writeText(text).then(() => {
      this.copied = true;
      this.cdr.markForCheck();
    });
  }

  /** TSV of the selected range (with its column headers), or "" when nothing is selected. */
  selectionTsv(): string {
    if (!this.anchor || !this.focus) return "";
    const r0 = Math.min(this.anchor.row, this.focus.row);
    const r1 = Math.max(this.anchor.row, this.focus.row);
    const c0 = Math.min(this.anchor.col, this.focus.col);
    const c1 = Math.max(this.anchor.col, this.focus.col);
    return toTsv(
      this.columns.slice(c0, c1 + 1),
      this.view.slice(r0, r1 + 1).map((row) => row.slice(c0, c1 + 1)),
    );
  }

  onKey(event: KeyboardEvent): void {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "c") {
      const tsv = this.selectionTsv();
      if (tsv) {
        event.preventDefault();
        void navigator.clipboard?.writeText(tsv);
      }
    } else if (event.key === "Enter" && this.focus) {
      event.preventDefault();
      this.openDetail(this.focus.row, this.focus.col);
    } else if (event.key === "Escape" && this.detail) {
      this.closeDetail();
    }
  }

  copyAll(): void {
    void navigator.clipboard?.writeText(toTsv(this.columns, this.view));
  }

  private refreshView(): void {
    const q = this.filter.trim().toLowerCase();
    let rows = q ? this.rows.filter((row) => row.some((value) => cellText(value).toLowerCase().includes(q))) : this.rows;
    if (this.sortColumn !== null && this.sortColumn < this.columns.length) rows = sortRows(rows, this.sortColumn, this.sortDirection);
    this.view = rows;
  }
}
