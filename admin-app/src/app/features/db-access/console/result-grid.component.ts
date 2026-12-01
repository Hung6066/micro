import { ChangeDetectionStrategy, Component, EventEmitter, Input, OnChanges, Output } from "@angular/core";
import { ScrollingModule } from "@angular/cdk/scrolling";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { toTsv } from "./sql-text";

export const ROW_HEIGHT = 28;
export const COLUMN_WIDTH = 180;

interface CellPoint {
  row: number;
  col: number;
}

/** Display text of a cell; `null` is shown as a distinct NULL marker by the template. */
export function cellText(value: unknown): string {
  if (value === null || value === undefined) return "NULL";
  if (typeof value === "object") return JSON.stringify(value);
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

/**
 * Virtualized result grid (design 17): client-side sort and filter, first column pinned, cell range
 * selection and copy as TSV, NULL distinct from text, masked values arrive as ••• from the gateway.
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
    </div>
    <div class="grid" tabindex="0" (keydown)="onKey($event)" role="grid" [attr.aria-rowcount]="view.length + 1">
      <div class="header" role="row" [style.width.px]="totalWidth">
        @for (column of columns; track $index) {
          <button
            type="button"
            role="columnheader"
            class="cell head"
            [class.pinned]="$index === 0"
            [style.width.px]="columnWidth"
            [attr.aria-sort]="sortColumn === $index ? (sortDirection === 1 ? 'ascending' : 'descending') : 'none'"
            (click)="sortBy($index)"
          >
            {{ column }}{{ sortColumn === $index ? (sortDirection === 1 ? " ▲" : " ▼") : "" }}
          </button>
        }
      </div>
      <cdk-virtual-scroll-viewport class="body" [itemSize]="rowHeight" [style.width.px]="totalWidth">
        <div *cdkVirtualFor="let row of view; let r = index" class="row" role="row" [style.height.px]="rowHeight">
          @for (value of row; track $index) {
            <div
              role="gridcell"
              class="cell"
              [class.pinned]="$index === 0"
              [class.null]="value === null || value === undefined"
              [class.selected]="isSelected(r, $index)"
              [style.width.px]="columnWidth"
              [title]="text(value)"
              (mousedown)="select(r, $index, $event)"
            >
              {{ text(value) }}
            </div>
          }
        </div>
      </cdk-virtual-scroll-viewport>
    </div>
  `,
  styles: [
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
        line-height: 1.75rem;
        user-select: none;
      }
      .head {
        font: inherit;
        font-weight: 600;
        text-align: left;
        cursor: pointer;
        border-top: 0;
        border-left: 0;
      }
      .pinned {
        position: sticky;
        left: 0;
        z-index: 1;
      }
      .null {
        color: var(--color-text-muted, #9ca3af);
        font-style: italic;
      }
      .selected {
        background: var(--color-primary-soft, #dbeafe);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.75rem;
      }
      .link {
        background: none;
        border: 0;
        padding: 0;
        cursor: pointer;
        color: var(--color-primary, #1d4ed8);
      }
    `,
  ],
})
export class ResultGridComponent implements OnChanges {
  @Input() columns: string[] = [];
  @Input() rows: unknown[][] = [];
  @Input() canLoadMore = false;
  @Output() loadMore = new EventEmitter<void>();

  readonly rowHeight = ROW_HEIGHT;
  readonly columnWidth = COLUMN_WIDTH;
  filter = "";
  sortColumn: number | null = null;
  sortDirection: 1 | -1 = 1;
  view: unknown[][] = [];
  private anchor: CellPoint | null = null;
  private focus: CellPoint | null = null;

  get totalWidth(): number {
    return Math.max(1, this.columns.length) * COLUMN_WIDTH;
  }

  ngOnChanges(): void {
    this.anchor = this.focus = null;
    this.refreshView();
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
