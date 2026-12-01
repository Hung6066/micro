import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  ElementRef,
  EventEmitter,
  Input,
  OnChanges,
  Output,
  ViewChild,
  inject,
} from "@angular/core";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  CHART_TYPES,
  ChartModel,
  ChartSpec,
  ChartType,
  HEIGHT,
  MARGIN,
  MAX_SERIES,
  PIE_DARK,
  PIE_LIGHT,
  SERIES_DARK,
  SERIES_LIGHT,
  WIDTH,
  buildChart,
  defaultSpec,
  formatNumber,
  numericColumns,
} from "./chart-model";

/** What the page needs to audit and save a PNG export (design 18.7). */
export interface ChartExport {
  blob: Blob;
  sha256: string;
  chartType: ChartType;
  columns: string[];
  rowCount: number;
}

const THEME = {
  light: { surface: "#fcfcfb", text: "#52514e", grid: "#e5e4df", series: SERIES_LIGHT, pie: PIE_LIGHT },
  dark: { surface: "#1a1a19", text: "#c3c2b7", grid: "#3a3a37", series: SERIES_DARK, pie: PIE_DARK },
};

/**
 * Chart from the current result (design 18.7): bar, line, area, pie or scatter, axes chosen from the result
 * columns. Drawn in the browser on the rows already returned and masked; nothing is sent anywhere. One y axis
 * only; a legend from two series; hover shows the values; the grid stays the table view.
 */
@Component({
  selector: "app-result-chart",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <div class="controls">
      <label>
        {{ "admin.dbAccessChartType" | hhTranslate: "Chart" }}
        <select [value]="spec?.type ?? 'bar'" (change)="setType($any($event.target).value)">
          @for (type of types; track type) {
            <option [value]="type">{{ type }}</option>
          }
        </select>
      </label>
      <label>
        X
        <select [value]="spec?.x ?? 0" (change)="setX(+$any($event.target).value)">
          @for (column of columns; track $index) {
            <option [value]="$index">{{ column }}</option>
          }
        </select>
      </label>
      <span class="ys" role="group" [attr.aria-label]="'admin.dbAccessChartValues' | hhTranslate: 'Values'">
        Y:
        @for (col of numeric; track col) {
          @if (col !== spec?.x) {
            <label class="check">
              <input type="checkbox" [checked]="spec?.y?.includes(col)" (change)="toggleY(col, $any($event.target).checked)" />
              {{ columns[col] }}
            </label>
          }
        } @empty {
          <span class="muted">{{ "admin.dbAccessChartNoNumbers" | hhTranslate: "No numeric column in this result." }}</span>
        }
      </span>
      @if (canExport && model?.rowsUsed) {
        <button type="button" class="link" (click)="exportPng()" [disabled]="exporting">
          ⤓ PNG
        </button>
      }
    </div>
    @if (model?.warning) {
      <div class="banner warning">{{ model!.warning }}</div>
    }
    @if (model && model.rowsUsed && spec) {
      @if (model.seriesNames.length > 1) {
        <ul class="legend">
          @for (name of model.seriesNames; track $index) {
            <li><span class="swatch" [style.background]="theme.series[$index]"></span>{{ name }}</li>
          }
        </ul>
      }
      <div class="frame" (mouseleave)="tip = null">
        <svg
          #svg
          xmlns="http://www.w3.org/2000/svg"
          [attr.viewBox]="'0 0 ' + width + ' ' + height"
          [attr.width]="width"
          [attr.height]="height"
          role="img"
          [attr.aria-label]="spec.type + ' chart of ' + model.seriesNames.join(', ') + ' by ' + columns[spec.x]"
        >
          <rect x="0" y="0" [attr.width]="width" [attr.height]="height" [attr.fill]="theme.surface" />
          @if (spec.type !== "pie") {
            @for (tick of model.yTicks; track $index) {
              <line [attr.x1]="margin.left" [attr.x2]="width - margin.right" [attr.y1]="tick.y" [attr.y2]="tick.y" [attr.stroke]="theme.grid" stroke-width="1" />
              <text [attr.x]="margin.left - 6" [attr.y]="tick.y + 4" text-anchor="end" font-size="11" [attr.fill]="theme.text">{{ tick.text }}</text>
            }
            @for (label of model.xLabels; track $index) {
              <text [attr.x]="label.x" [attr.y]="height - margin.bottom + 16" text-anchor="middle" font-size="11" [attr.fill]="theme.text">{{ label.text }}</text>
            }
          }
          @for (bar of model.bars; track $index) {
            <path
              [attr.d]="bar.path"
              [attr.fill]="theme.series[bar.series]"
              (mouseenter)="show(bar.cx, bar.cy, bar.label, model.seriesNames[bar.series], bar.value)"
            />
          }
          @for (line of model.lines; track $index) {
            @if (line.area) {
              <path [attr.d]="line.area" [attr.fill]="theme.series[line.series]" fill-opacity="0.18" stroke="none" />
            }
            <path [attr.d]="line.path" fill="none" [attr.stroke]="theme.series[line.series]" stroke-width="2" stroke-linejoin="round" />
          }
          @for (dot of model.dots; track $index) {
            <circle
              [attr.cx]="dot.x"
              [attr.cy]="dot.y"
              [attr.r]="spec.type === 'scatter' ? 4 : 3"
              [attr.fill]="theme.series[dot.series]"
              [attr.stroke]="theme.surface"
              stroke-width="2"
              (mouseenter)="show(dot.x, dot.y, dot.label, model.seriesNames[dot.series], dot.value)"
            />
          }
          @for (slice of model.slices; track $index) {
            <path
              [attr.d]="slice.path"
              [attr.fill]="theme.pie[slice.color]"
              [attr.stroke]="theme.surface"
              stroke-width="2"
              (mouseenter)="show(slice.cx, slice.cy, slice.label, (slice.share * 100).toFixed(1) + '%', slice.value)"
            />
            @if (slice.share >= 0.06) {
              <text [attr.x]="slice.cx" [attr.y]="slice.cy" text-anchor="middle" font-size="11" fill="#ffffff">{{ (slice.share * 100).toFixed(0) }}%</text>
            }
          }
        </svg>
        @if (tip) {
          <div class="tip" role="status" [style.left.%]="(tip.x / width) * 100" [style.top.%]="(tip.y / height) * 100">
            <strong>{{ tip.label }}</strong>
            <div>{{ tip.series }}: {{ tip.value }}</div>
          </div>
        }
      </div>
      @if (spec.type === "pie") {
        <ul class="legend">
          @for (slice of model.slices; track $index) {
            <li><span class="swatch" [style.background]="theme.pie[slice.color]"></span>{{ slice.label }} · {{ (slice.share * 100).toFixed(1) }}%</li>
          }
        </ul>
      }
      <p class="muted">{{ model.rowsUsed }} {{ "admin.dbAccessRowsLabel" | hhTranslate: "rows" }} · {{ "admin.dbAccessChartLocal" | hhTranslate: "drawn in your browser from the rows above; nothing is sent" }}</p>
    } @else if (spec) {
      <p class="muted">{{ "admin.dbAccessChartEmpty" | hhTranslate: "Nothing to draw with these columns." }}</p>
    }
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .controls {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-md);
        align-items: center;
        font-size: 0.85rem;
      }
      .ys {
        display: inline-flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .check {
        display: inline-flex;
        gap: var(--space-xs, 0.25rem);
        align-items: center;
      }
      .frame {
        position: relative;
        max-width: 100%;
        overflow-x: auto;
      }
      svg {
        display: block;
        max-width: 100%;
        height: auto;
      }
      .tip {
        position: absolute;
        transform: translate(-50%, calc(-100% - 0.5rem));
        pointer-events: none;
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface, #fff);
        color: var(--color-text, #111);
        font-size: 0.8rem;
        white-space: nowrap;
        box-shadow: var(--shadow-sm, 0 0.125rem 0.375rem rgba(0, 0, 0, 0.15));
      }
      .legend {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-md);
        list-style: none;
        margin: 0;
        padding: 0;
        font-size: 0.8rem;
        color: var(--color-text, inherit);
      }
      .swatch {
        display: inline-block;
        width: 0.75rem;
        height: 0.75rem;
        border-radius: 0.15rem;
        margin-right: var(--space-xs, 0.25rem);
        vertical-align: middle;
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
        margin: 0;
      }
    `,
  ],
})
export class ResultChartComponent implements OnChanges {
  private readonly cdr = inject(ChangeDetectorRef);

  @ViewChild("svg") svg?: ElementRef<SVGSVGElement>;
  @Input() columns: string[] = [];
  @Input() rows: unknown[][] = [];
  /** Server flag and the grant's export flag (design 18.7: a PNG counts as an export). */
  @Input() canExport = false;
  @Output() exported = new EventEmitter<ChartExport>();

  readonly types = CHART_TYPES;
  readonly width = WIDTH;
  readonly height = HEIGHT;
  readonly margin = MARGIN;
  spec: ChartSpec | null = null;
  model: ChartModel | null = null;
  numeric: number[] = [];
  tip: { x: number; y: number; label: string; series: string; value: string } | null = null;
  exporting = false;
  private columnsKey = "";

  get theme() {
    const root = globalThis.document?.documentElement;
    const forced = root?.getAttribute("data-theme");
    const dark = forced ? forced === "dark" : !!globalThis.matchMedia?.("(prefers-color-scheme: dark)").matches;
    return dark ? THEME.dark : THEME.light;
  }

  ngOnChanges(): void {
    this.numeric = numericColumns(this.columns, this.rows);
    const key = this.columns.join("\u0001");
    if (key !== this.columnsKey || !this.spec) {
      this.columnsKey = key;
      this.spec = defaultSpec(this.columns, this.rows);
    }
    this.rebuild();
  }

  setType(type: ChartType): void {
    if (!this.spec) return;
    this.spec = { ...this.spec, type, y: this.spec.y.slice(0, MAX_SERIES[type]) };
    this.rebuild();
  }

  setX(x: number): void {
    if (!this.spec) return;
    this.spec = { ...this.spec, x, y: this.spec.y.filter((col) => col !== x) };
    this.rebuild();
  }

  toggleY(col: number, on: boolean): void {
    if (!this.spec) return;
    const y = on ? [...this.spec.y.filter((c) => c !== col), col] : this.spec.y.filter((c) => c !== col);
    this.spec = { ...this.spec, y: y.slice(-MAX_SERIES[this.spec.type]) };
    this.rebuild();
  }

  show(x: number, y: number, label: string, series: string, value: number): void {
    this.tip = { x, y, label, series, value: formatNumber(value) };
  }

  /** Renders the SVG to a 2x PNG, hashes it, and hands it to the page (which audits before saving). */
  async exportPng(): Promise<void> {
    const svg = this.svg?.nativeElement;
    if (!svg || !this.spec || !this.model) return;
    this.exporting = true;
    try {
      const markup = new XMLSerializer().serializeToString(svg);
      const url = URL.createObjectURL(new Blob([markup], { type: "image/svg+xml;charset=utf-8" }));
      const image = new Image();
      await new Promise<void>((resolve, reject) => {
        image.onload = () => resolve();
        image.onerror = () => reject(new Error("render failed"));
        image.src = url;
      });
      const canvas = document.createElement("canvas");
      canvas.width = WIDTH * 2;
      canvas.height = HEIGHT * 2;
      canvas.getContext("2d")!.drawImage(image, 0, 0, canvas.width, canvas.height);
      URL.revokeObjectURL(url);
      const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, "image/png"));
      if (!blob) return;
      const digest = await crypto.subtle.digest("SHA-256", await blob.arrayBuffer());
      const sha256 = [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, "0")).join("");
      this.exported.emit({
        blob, sha256, chartType: this.spec.type,
        columns: [this.columns[this.spec.x], ...this.spec.y.map((col) => this.columns[col])],
        rowCount: this.model.rowsUsed,
      });
    } finally {
      this.exporting = false;
      this.cdr.markForCheck();
    }
  }

  private rebuild(): void {
    this.tip = null;
    this.model = this.spec ? buildChart(this.columns, this.rows, this.spec) : null;
  }
}
