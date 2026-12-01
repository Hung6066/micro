import { ChangeDetectionStrategy, Component, EventEmitter, Input, OnChanges, Output } from "@angular/core";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbSchema } from "./sql-text";
import { ERD_HEADER, ERD_ROW, ErdLayout, layoutErd } from "./erd-layout";

/** Schema diagram (Supabase-like, item 2): tables, PK/FK columns and foreign keys of one schema. Read-only. */
@Component({
  selector: "app-erd",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <div class="bar">
      <label>
        Schema
        <select [value]="schemaName" (change)="setSchema($any($event.target).value)">
          @for (s of schema?.schemas ?? []; track s.name) {
            <option [value]="s.name">{{ s.name }} ({{ s.tables.length }})</option>
          }
        </select>
      </label>
      <input
        type="search"
        [value]="filter"
        (input)="setFilter($any($event.target).value)"
        [placeholder]="'admin.dbAccessSchemaFilter' | hhTranslate: 'Filter tables and columns'"
        [attr.aria-label]="'admin.dbAccessSchemaFilter' | hhTranslate: 'Filter tables and columns'"
      />
      <button type="button" class="link" (click)="zoom(-0.1)" [attr.aria-label]="'admin.dbAccessZoomOut' | hhTranslate: 'Zoom out'">−</button>
      <span class="muted">{{ (scale * 100).toFixed(0) }}%</span>
      <button type="button" class="link" (click)="zoom(0.1)" [attr.aria-label]="'admin.dbAccessZoomIn' | hhTranslate: 'Zoom in'">+</button>
      <span class="muted">{{ layout.boxes.length }} {{ "admin.dbAccessTables" | hhTranslate: "tables" }} · {{ layout.edges.length }} FK</span>
    </div>
    @if (!schema) {
      <p class="muted">{{ "admin.dbAccessSchemaEmpty" | hhTranslate: "The schema loads when the session opens." }}</p>
    } @else if (!layout.boxes.length) {
      <p class="muted">{{ "admin.dbAccessNoTables" | hhTranslate: "No tables match." }}</p>
    } @else {
      <div class="canvas">
        <svg
          [attr.width]="layout.width * scale"
          [attr.height]="layout.height * scale"
          [attr.viewBox]="'0 0 ' + layout.width + ' ' + layout.height"
          role="img"
          [attr.aria-label]="'admin.dbAccessDiagram' | hhTranslate: 'Schema diagram'"
        >
          <defs>
            <marker id="erd-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse">
              <path d="M 0 0 L 10 5 L 0 10 z" class="arrow" />
            </marker>
          </defs>
          @for (edge of layout.edges; track $index) {
            <path [attr.d]="edge.path" class="edge" [class.hot]="hover === edge.from || hover === edge.to" marker-end="url(#erd-arrow)">
              <title>{{ edge.label }}</title>
            </path>
          }
          @for (box of layout.boxes; track box.key) {
            <g
              class="box"
              [attr.transform]="'translate(' + box.x + ',' + box.y + ')'"
              (mouseenter)="hover = box.key"
              (mouseleave)="hover = null"
              (click)="openTable.emit({ schema: box.schema, table: box.table.name })"
              (keydown.enter)="openTable.emit({ schema: box.schema, table: box.table.name })"
              tabindex="0"
              role="button"
              [attr.aria-label]="box.table.name"
            >
              <rect class="frame" [attr.width]="box.width" [attr.height]="box.height" rx="4" />
              <rect class="head" [attr.width]="box.width" [attr.height]="header" rx="4" />
              <text class="title" x="8" y="17">{{ box.table.name }}</text>
              <text class="count" [attr.x]="box.width - 8" y="17" text-anchor="end">{{ estimate(box.table.row_estimate) }}</text>
              @for (c of box.shown; track c.name; let i = $index) {
                <text class="col" x="8" [attr.y]="header + i * row + 13">
                  {{ c.pk ? "🔑 " : isFk(box.table, c.name) ? "↗ " : "" }}{{ c.name }}{{ c.masked ? " 🔒" : "" }}
                </text>
                <text class="type" [attr.x]="box.width - 8" [attr.y]="header + i * row + 13" text-anchor="end">{{ shortType(c.type) }}</text>
              }
              @if (box.hidden) {
                <text class="type" x="8" [attr.y]="header + box.shown.length * row + 13">+{{ box.hidden }} {{ "admin.dbAccessMoreColumns" | hhTranslate: "more columns" }}</text>
              }
              <title>{{ box.schema }}.{{ box.table.name }} — {{ "admin.dbAccessOpenTable" | hhTranslate: "click to open the table" }}</title>
            </g>
          }
        </svg>
      </div>
    }
  `,
  styles: [
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .bar {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .canvas {
        overflow: auto;
        max-height: 70vh;
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface-alt, #f9fafb);
      }
      .box {
        cursor: pointer;
        outline: none;
      }
      .frame {
        fill: var(--color-surface, #fff);
        stroke: var(--color-border-strong, #9ca3af);
      }
      .box:hover .frame,
      .box:focus .frame {
        stroke: var(--color-primary, #1d4ed8);
        stroke-width: 2;
      }
      .head {
        fill: var(--color-primary-soft, #dbeafe);
      }
      .title {
        font-weight: 600;
        font-size: 0.8125rem;
      }
      .count,
      .type {
        font-size: 0.6875rem;
        fill: var(--color-text-muted, #6b7280);
      }
      .col {
        font-size: 0.75rem;
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .edge {
        fill: none;
        stroke: var(--color-text-muted, #9ca3af);
        stroke-width: 1.2;
      }
      .edge.hot {
        stroke: var(--color-primary, #1d4ed8);
        stroke-width: 2;
      }
      .arrow {
        fill: var(--color-text-muted, #9ca3af);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      .link {
        background: none;
        border: 0;
        cursor: pointer;
        color: var(--color-primary, #1d4ed8);
        font-size: 1rem;
      }
    `,
  ],
})
export class ErdComponent implements OnChanges {
  @Input() schema: DbSchema | null = null;
  @Output() openTable = new EventEmitter<{ schema: string; table: string }>();

  readonly header = ERD_HEADER;
  readonly row = ERD_ROW;
  schemaName = "public";
  filter = "";
  scale = 1;
  hover: string | null = null;
  layout: ErdLayout = { boxes: [], edges: [], width: 0, height: 0 };

  ngOnChanges(): void {
    if (this.schema && !this.schema.schemas.some((s) => s.name === this.schemaName))
      this.schemaName = this.schema.schemas[0]?.name ?? "public";
    this.relayout();
  }

  setSchema(name: string): void {
    this.schemaName = name;
    this.relayout();
  }

  setFilter(value: string): void {
    this.filter = value;
    this.relayout();
  }

  zoom(delta: number): void {
    this.scale = Math.min(2, Math.max(0.3, Math.round((this.scale + delta) * 10) / 10));
  }

  isFk(table: DbSchema["schemas"][number]["tables"][number], column: string): boolean {
    return table.foreign_keys.some((fk) => fk.columns.includes(column));
  }

  shortType(type: string): string {
    return type.length > 18 ? `${type.slice(0, 17)}…` : type;
  }

  estimate(rows: number): string {
    if (rows < 0) return "—";
    if (rows >= 1_000_000) return `${(rows / 1_000_000).toFixed(1)}M`;
    if (rows >= 1_000) return `${(rows / 1_000).toFixed(1)}k`;
    return String(rows);
  }

  private relayout(): void {
    this.layout = layoutErd(this.schema, this.schemaName, this.filter);
  }
}
