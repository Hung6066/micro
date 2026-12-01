/**
 * Charts from a query result (design 18.7), computed in the browser on the rows already returned (and masked).
 * Pure functions so the geometry is testable. Palette: the dataviz skill's validated reference categorical
 * order (slots 1-4, light and dark); scatter is capped at 3 series (the all-pairs-safe slots), bar/line/area at 4,
 * pie at 6 slices plus "Other".
 */
export type ChartType = "bar" | "line" | "area" | "pie" | "scatter";
export const CHART_TYPES: readonly ChartType[] = ["bar", "line", "area", "pie", "scatter"];

export const SERIES_LIGHT = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100"] as const;
export const SERIES_DARK = ["#3987e5", "#d95926", "#199e70", "#c98500"] as const;
/** Pie slices: categorical slots 1-6 of the same palette, then a neutral "Other". */
export const PIE_LIGHT = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#8f8e88"] as const;
export const PIE_DARK = ["#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#0ca30c", "#77766f"] as const;

export const MAX_SERIES: Record<ChartType, number> = { bar: 4, line: 4, area: 4, pie: 1, scatter: 3 };
export const MAX_PIE_SLICES = 6;

export const WIDTH = 640;
export const HEIGHT = 300;
export const MARGIN = { top: 12, right: 16, bottom: 48, left: 56 };

export interface ChartSpec {
  type: ChartType;
  x: number;
  y: number[];
}

export interface ChartPoint {
  x: number;
  y: number;
  label: string;
  value: number;
  series: number;
}

export interface ChartModel {
  type: ChartType;
  xLabels: { x: number; text: string }[];
  yTicks: { y: number; text: string }[];
  /** bar: rects with rounded top paths; line/area: paths; scatter: dots; pie: slice paths. */
  bars: { path: string; series: number; label: string; value: number; cx: number; cy: number }[];
  lines: { path: string; area: string | null; series: number }[];
  dots: ChartPoint[];
  slices: { path: string; color: number; label: string; value: number; share: number; cx: number; cy: number }[];
  seriesNames: string[];
  rowsUsed: number;
  warning: string | null;
}

/** A number from a cell (numbers and numeric strings); null otherwise. */
export function toNumber(value: unknown): number | null {
  if (typeof value === "number" && Number.isFinite(value)) return value;
  if (typeof value === "string" && value.trim() !== "" && /^-?\d+(\.\d+)?([eE][-+]?\d+)?$/.test(value.trim())) return Number(value);
  return null;
}

/** Columns where every non-NULL value of the first 200 rows is numeric (and at least one is). */
export function numericColumns(columns: string[], rows: unknown[][]): number[] {
  return columns
    .map((_, col) => col)
    .filter((col) => {
      let seen = 0;
      for (const row of rows.slice(0, 200)) {
        const value = row[col];
        if (value === null || value === undefined) continue;
        if (toNumber(value) === null) return false;
        seen++;
      }
      return seen > 0;
    });
}

/** A default spec: first non-numeric column (or first column) on x, the first numeric other column on y. */
export function defaultSpec(columns: string[], rows: unknown[][]): ChartSpec | null {
  const numeric = numericColumns(columns, rows);
  const x = columns.findIndex((_, col) => !numeric.includes(col));
  const xCol = x >= 0 ? x : 0;
  const y = numeric.filter((col) => col !== xCol);
  if (!y.length) return null;
  return { type: x >= 0 ? "bar" : "line", x: xCol, y: [y[0]] };
}

/** Rounded "nice" ticks covering [min, max] including 0. */
export function niceTicks(min: number, max: number, count = 5): number[] {
  let lo = Math.min(0, min);
  let hi = Math.max(0, max);
  if (lo === hi) hi = lo + 1;
  const raw = (hi - lo) / count;
  const power = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * power).find((s) => s >= raw) ?? raw;
  lo = Math.floor(lo / step) * step;
  hi = Math.ceil(hi / step) * step;
  const ticks: number[] = [];
  for (let v = lo; v <= hi + step / 2; v += step) ticks.push(Number(v.toPrecision(12)));
  return ticks;
}

export function formatNumber(value: number): string {
  const abs = Math.abs(value);
  if (abs >= 1e9) return `${(value / 1e9).toFixed(1)}B`;
  if (abs >= 1e6) return `${(value / 1e6).toFixed(1)}M`;
  if (abs >= 1e3) return `${(value / 1e3).toFixed(1)}k`;
  return Number.isInteger(value) ? String(value) : value.toFixed(2);
}

const text = (value: unknown) => (value === null || value === undefined ? "NULL" : typeof value === "object" ? JSON.stringify(value) : String(value));

export function buildChart(columns: string[], rows: unknown[][], spec: ChartSpec): ChartModel {
  const cap = MAX_SERIES[spec.type];
  const ys = spec.y.filter((col) => col !== spec.x && col < columns.length).slice(0, cap);
  const warning = spec.y.length > ys.length ? `Only ${cap} series fit this chart; the rest are not drawn.` : null;
  const model: ChartModel = {
    type: spec.type, xLabels: [], yTicks: [], bars: [], lines: [], dots: [], slices: [],
    seriesNames: ys.map((col) => columns[col]), rowsUsed: 0, warning,
  };
  if (!ys.length) return model;
  const plotW = WIDTH - MARGIN.left - MARGIN.right;
  const plotH = HEIGHT - MARGIN.top - MARGIN.bottom;

  if (spec.type === "pie") {
    // Sum by category, biggest first; the tail folds into "Other".
    const sums = new Map<string, number>();
    for (const row of rows) {
      const v = toNumber(row[ys[0]]);
      if (v === null || v <= 0) continue;
      const key = text(row[spec.x]);
      sums.set(key, (sums.get(key) ?? 0) + v);
    }
    const ordered = [...sums.entries()].sort((a, b) => b[1] - a[1]);
    const head = ordered.slice(0, MAX_PIE_SLICES);
    const rest = ordered.slice(MAX_PIE_SLICES).reduce((sum, [, v]) => sum + v, 0);
    const parts = rest > 0 ? [...head, ["Other", rest] as [string, number]] : head;
    const total = parts.reduce((sum, [, v]) => sum + v, 0);
    const cx = WIDTH / 2;
    const cy = HEIGHT / 2;
    const r = Math.min(WIDTH, HEIGHT) / 2 - 16;
    let angle = -Math.PI / 2;
    parts.forEach(([label, value], i) => {
      const sweep = (value / total) * Math.PI * 2;
      const end = angle + sweep;
      const large = sweep > Math.PI ? 1 : 0;
      const p = (a: number) => `${(cx + r * Math.cos(a)).toFixed(2)} ${(cy + r * Math.sin(a)).toFixed(2)}`;
      const path = parts.length === 1
        ? `M ${cx - r} ${cy} A ${r} ${r} 0 1 1 ${cx + r} ${cy} A ${r} ${r} 0 1 1 ${cx - r} ${cy} Z`
        : `M ${cx} ${cy} L ${p(angle)} A ${r} ${r} 0 ${large} 1 ${p(end)} Z`;
      const mid = angle + sweep / 2;
      model.slices.push({
        path, color: label === "Other" && rest > 0 && i === parts.length - 1 ? 6 : i, label, value, share: value / total,
        cx: cx + (r * 0.62) * Math.cos(mid), cy: cy + (r * 0.62) * Math.sin(mid),
      });
      angle = end;
    });
    model.rowsUsed = rows.length;
    return model;
  }

  if (spec.type === "scatter") {
    const points = rows
      .map((row) => ({ x: toNumber(row[spec.x]), ys: ys.map((col) => toNumber(row[col])) }))
      .filter((p) => p.x !== null) as { x: number; ys: (number | null)[] }[];
    const xs = points.map((p) => p.x);
    const allY = points.flatMap((p) => p.ys.filter((v): v is number => v !== null));
    if (!xs.length || !allY.length) return model;
    const xTicks = niceTicks(Math.min(...xs), Math.max(...xs));
    const yTicks = niceTicks(Math.min(...allY), Math.max(...allY));
    const sx = (v: number) => MARGIN.left + ((v - xTicks[0]) / (xTicks[xTicks.length - 1] - xTicks[0])) * plotW;
    const sy = (v: number) => MARGIN.top + plotH - ((v - yTicks[0]) / (yTicks[yTicks.length - 1] - yTicks[0])) * plotH;
    model.xLabels = xTicks.map((v) => ({ x: sx(v), text: formatNumber(v) }));
    model.yTicks = yTicks.map((v) => ({ y: sy(v), text: formatNumber(v) }));
    for (const p of points)
      p.ys.forEach((v, series) => {
        if (v !== null) model.dots.push({ x: sx(p.x), y: sy(v), label: formatNumber(p.x), value: v, series });
      });
    model.rowsUsed = points.length;
    return model;
  }

  // bar / line / area: x is a category axis in row order.
  const cats = rows.map((row) => text(row[spec.x]));
  const values = ys.map((col) => rows.map((row) => toNumber(row[col])));
  const allY = values.flat().filter((v): v is number => v !== null);
  if (!cats.length || !allY.length) return model;
  const yTicks = niceTicks(Math.min(...allY), Math.max(...allY));
  const y0 = yTicks[0];
  const y1 = yTicks[yTicks.length - 1];
  const sy = (v: number) => MARGIN.top + plotH - ((v - y0) / (y1 - y0)) * plotH;
  model.yTicks = yTicks.map((v) => ({ y: sy(v), text: formatNumber(v) }));
  const band = plotW / cats.length;
  const center = (i: number) => MARGIN.left + band * i + band / 2;
  const every = Math.max(1, Math.ceil(cats.length / 12));
  model.xLabels = cats.map((c, i) => ({ x: center(i), text: c.length > 14 ? `${c.slice(0, 13)}…` : c })).filter((_, i) => i % every === 0);
  model.rowsUsed = cats.length;

  if (spec.type === "bar") {
    const gap = 2;
    const groupW = Math.max(2, band * 0.8);
    const barW = Math.max(1, (groupW - gap * (ys.length - 1)) / ys.length);
    const base = sy(Math.max(y0, Math.min(0, y1)));
    values.forEach((series, s) =>
      series.forEach((v, i) => {
        if (v === null) return;
        const x = MARGIN.left + band * i + (band - groupW) / 2 + s * (barW + gap);
        const top = sy(v);
        const h = Math.abs(base - top);
        const yTop = Math.min(base, top);
        const r = Math.min(4, barW / 2, h);
        // Rounded at the data end only, anchored square on the baseline.
        const path = v >= 0
          ? `M ${x} ${base} V ${yTop + r} Q ${x} ${yTop} ${x + r} ${yTop} H ${x + barW - r} Q ${x + barW} ${yTop} ${x + barW} ${yTop + r} V ${base} Z`
          : `M ${x} ${base} V ${yTop + h - r} Q ${x} ${yTop + h} ${x + r} ${yTop + h} H ${x + barW - r} Q ${x + barW} ${yTop + h} ${x + barW} ${yTop + h - r} V ${base} Z`;
        model.bars.push({ path, series: s, label: cats[i], value: v, cx: x + barW / 2, cy: top });
      }),
    );
    return model;
  }

  values.forEach((series, s) => {
    let path = "";
    let started = false;
    let first = -1;
    let last = -1;
    series.forEach((v, i) => {
      if (v === null) {
        started = false;
        return;
      }
      path += `${started ? "L" : "M"} ${center(i).toFixed(2)} ${sy(v).toFixed(2)} `;
      started = true;
      if (first < 0) first = i;
      last = i;
      model.dots.push({ x: center(i), y: sy(v), label: cats[i], value: v, series: s });
    });
    const base = sy(Math.max(y0, Math.min(0, y1)));
    const area = spec.type === "area" && first >= 0
      ? `${path}L ${center(last).toFixed(2)} ${base} L ${center(first).toFixed(2)} ${base} Z`
      : null;
    model.lines.push({ path: path.trim(), area, series: s });
  });
  return model;
}
