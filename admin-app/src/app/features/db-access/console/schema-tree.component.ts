import { ChangeDetectionStrategy, Component, EventEmitter, Input, Output } from "@angular/core";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbSchema, DbSchemaTable, quoteIdent } from "./sql-text";

export interface SchemaTreeTable {
  schema: string;
  table: DbSchemaTable;
  qualified: string;
}

/** Schema panel (design 17): schema -> table/view -> columns with PK/FK/index marks and row estimates. */
@Component({
  selector: "app-schema-tree",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <div class="head">
      <input
        type="search"
        class="filter"
        [value]="filter"
        (input)="filter = $any($event.target).value"
        [attr.aria-label]="'admin.dbAccessSchemaFilter' | hhTranslate: 'Filter tables and columns'"
        [placeholder]="'admin.dbAccessSchemaFilter' | hhTranslate: 'Filter tables and columns'"
      />
      <button type="button" class="link" (click)="refresh.emit()" [disabled]="loading">
        {{ "admin.refresh" | hhTranslate: "Refresh" }}
      </button>
    </div>
    @if (loading) {
      <p class="muted">{{ "admin.dbAccessSchemaLoading" | hhTranslate: "Loading schema…" }}</p>
    } @else if (!schema) {
      <p class="muted">{{ "admin.dbAccessSchemaEmpty" | hhTranslate: "The schema loads when the session opens." }}</p>
    } @else {
      @if (schema.truncated) {
        <p class="muted">{{ "admin.dbAccessSchemaTruncated" | hhTranslate: "Large schema: only part of it is listed." }}</p>
      }
      <ul class="tree" role="tree">
        @for (s of visibleSchemas; track s.name) {
          <li role="treeitem" aria-selected="false" [attr.aria-expanded]="isOpen('s:' + s.name)">
            <button type="button" class="node" (click)="toggle('s:' + s.name)">
              {{ isOpen("s:" + s.name) ? "▾" : "▸" }} {{ s.name }} <span class="muted">({{ s.tables.length }})</span>
            </button>
            @if (isOpen("s:" + s.name)) {
              <ul role="group">
                @for (t of s.tables; track t.name) {
                  <li role="treeitem" aria-selected="false" [attr.aria-expanded]="isOpen('t:' + s.name + '.' + t.name)">
                    <!-- One line per table: name (truncated, full name in the tooltip), row count, actions on hover/focus. -->
                    <div class="row">
                      <button
                        type="button"
                        class="node name"
                        (click)="toggle('t:' + s.name + '.' + t.name)"
                        (dblclick)="insert.emit(qualified(s.name, t.name))"
                        [title]="s.name + '.' + t.name + ' · ' + t.kind + ' · ~' + t.row_estimate + ' rows'"
                      >
                        <span class="caret">{{ isOpen("t:" + s.name + "." + t.name) ? "▾" : "▸" }}</span>
                        <span class="kind">{{ kindIcon(t.kind) }}</span>
                        <span class="label">{{ t.name }}</span>
                      </button>
                      <span class="count">{{ estimate(t.row_estimate) }}</span>
                      <span class="actions">
                        <button
                          type="button"
                          class="icon"
                          (click)="openTable.emit({ schema: s.name, table: t.name })"
                          [title]="'admin.dbAccessViewTable' | hhTranslate: 'View rows'"
                          [attr.aria-label]="('admin.dbAccessViewTable' | hhTranslate: 'View rows') + ' ' + t.name"
                        >▦</button>
                        <button
                          type="button"
                          class="icon"
                          (click)="selectTop.emit(qualified(s.name, t.name))"
                          [title]="'admin.dbAccessSelect100' | hhTranslate: 'SELECT 100'"
                          [attr.aria-label]="('admin.dbAccessSelect100' | hhTranslate: 'SELECT 100') + ' ' + t.name"
                        >▶</button>
                        <button
                          type="button"
                          class="icon"
                          (click)="copy(qualified(s.name, t.name))"
                          [title]="'admin.dbAccessCopyName' | hhTranslate: 'Copy name'"
                          [attr.aria-label]="('admin.dbAccessCopyName' | hhTranslate: 'Copy name') + ' ' + t.name"
                        >⧉</button>
                      </span>
                    </div>
                    @if (isOpen("t:" + s.name + "." + t.name)) {
                      <ul role="group">
                        @for (c of t.columns; track c.name) {
                          <li role="treeitem" aria-selected="false">
                            <button
                              type="button"
                              class="node name column"
                              (dblclick)="insert.emit(quote(c.name))"
                              [title]="c.name + ' · ' + c.type + (c.nullable ? '' : ' not null')"
                            >
                              <span class="label">{{ c.name }}</span>
                              <span class="muted type">{{ c.type }}</span>
                              @if (c.pk) {
                                <span class="badge">PK</span>
                              }
                              @if (isForeignKey(t, c.name)) {
                                <span class="badge">FK</span>
                              }
                              @if (isIndexed(t, c.name)) {
                                <span class="badge">IDX</span>
                              }
                              @if (c.masked) {
                                <span class="badge masked" [title]="'admin.dbAccessMaskedColumn' | hhTranslate: 'Masked by the gateway'"
                                  >🔒</span
                                >
                              }
                            </button>
                          </li>
                        }
                      </ul>
                    }
                  </li>
                }
              </ul>
            }
          </li>
        }
      </ul>
    }
  `,
  styles: [
    `
      :host {
        display: block;
        overflow: auto;
        font-size: 0.85rem;
      }
      .head {
        display: flex;
        gap: var(--space-sm);
        margin-bottom: var(--space-sm);
      }
      .filter {
        flex: 1;
        min-width: 0;
      }
      .tree,
      .tree ul {
        list-style: none;
        margin: 0;
        padding-left: var(--space-md);
      }
      .tree {
        padding-left: 0;
      }
      .row {
        display: flex;
        gap: var(--space-xs, 0.25rem);
        align-items: center;
        white-space: nowrap;
      }
      .row:hover {
        background: var(--color-surface-hover, #f3f4f6);
      }
      .name {
        display: flex;
        align-items: center;
        gap: var(--space-xs, 0.25rem);
        flex: 1;
        min-width: 0;
        white-space: nowrap;
      }
      .label {
        overflow: hidden;
        text-overflow: ellipsis;
        min-width: 0;
      }
      .type {
        flex: none;
      }
      .column {
        width: 100%;
      }
      .caret,
      .kind {
        flex: none;
      }
      .count {
        flex: none;
        color: var(--color-text-muted, #6b7280);
        font-size: 0.75rem;
        font-variant-numeric: tabular-nums;
      }
      /* Actions take no room until the row is hovered or focused (keyboard users get them on focus). */
      .actions {
        display: none;
        flex: none;
        gap: var(--space-xs, 0.25rem);
      }
      .row:hover .actions,
      .row:focus-within .actions {
        display: inline-flex;
      }
      .icon {
        background: none;
        border: 0;
        padding: 0 var(--space-xs, 0.25rem);
        cursor: pointer;
        color: var(--color-primary, #1d4ed8);
        font-size: 0.8rem;
      }
      .node {
        background: none;
        border: 0;
        padding: 0;
        cursor: pointer;
        text-align: left;
        font: inherit;
        color: inherit;
      }
      .link {
        background: none;
        border: 0;
        padding: 0;
        cursor: pointer;
        font-size: 0.75rem;
        color: var(--color-primary, #1d4ed8);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.75rem;
      }
      .badge {
        font-size: 0.65rem;
        border: thin solid currentColor;
        border-radius: var(--radius-sm, 0.25rem);
        padding: 0 var(--space-xs, 0.25rem);
        margin-left: var(--space-xs, 0.25rem);
      }
      .masked {
        border: 0;
      }
    `,
  ],
})
export class SchemaTreeComponent {
  @Input() schema: DbSchema | null = null;
  @Input() loading = false;
  @Output() insert = new EventEmitter<string>();
  @Output() selectTop = new EventEmitter<string>();
  @Output() refresh = new EventEmitter<void>();
  @Output() openTable = new EventEmitter<{ schema: string; table: string }>();

  filter = "";
  private readonly open = new Set<string>(["s:public"]);

  get visibleSchemas(): DbSchema["schemas"] {
    const q = this.filter.trim().toLowerCase();
    if (!this.schema) return [];
    if (!q) return this.schema.schemas;
    return this.schema.schemas
      .map((s) => ({
        name: s.name,
        tables: s.tables.filter(
          (t) => t.name.toLowerCase().includes(q) || t.columns.some((c) => c.name.toLowerCase().includes(q)),
        ),
      }))
      .filter((s) => s.tables.length > 0);
  }

  isOpen(key: string): boolean {
    return this.open.has(key) || (this.filter.trim().length > 0 && key.startsWith("s:"));
  }

  toggle(key: string): void {
    if (this.open.has(key)) this.open.delete(key);
    else this.open.add(key);
  }

  qualified(schema: string, table: string): string {
    return schema === "public" ? quoteIdent(table) : `${quoteIdent(schema)}.${quoteIdent(table)}`;
  }

  quote(name: string): string {
    return quoteIdent(name);
  }

  isForeignKey(table: DbSchemaTable, column: string): boolean {
    return table.foreign_keys.some((fk) => fk.columns.includes(column));
  }

  isIndexed(table: DbSchemaTable, column: string): boolean {
    return table.indexes.some((index) => index.columns.includes(column));
  }

  kindIcon(kind: DbSchemaTable["kind"]): string {
    return kind === "table" ? "▦" : kind === "view" ? "◫" : kind === "matview" ? "◩" : "⇄";
  }

  estimate(rows: number): string {
    // Postgres reports -1 for a table that was never analysed: the count is unknown, not zero.
    if (rows < 0) return "—";
    if (rows >= 1_000_000) return `${(rows / 1_000_000).toFixed(1)}M`;
    if (rows >= 1_000) return `${(rows / 1_000).toFixed(1)}k`;
    return String(Math.max(0, rows));
  }

  copy(text: string): void {
    void navigator.clipboard?.writeText(text);
  }
}
