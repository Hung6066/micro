import { MAX_PIE_SLICES, buildChart, defaultSpec, niceTicks, numericColumns, toNumber } from "./chart-model";

describe("chart model", () => {
  const columns = ["status", "orders", "revenue", "note"];
  const rows: unknown[][] = [
    ["paid", 10, "1200.50", "a"],
    ["open", 4, "300", null],
    ["void", null, "0", "c"],
  ];

  it("detects numeric columns (numbers and numeric strings, NULL ignored) and picks a default", () => {
    expect(toNumber("12.5")).toBe(12.5);
    expect(toNumber("12a")).toBeNull();
    expect(numericColumns(columns, rows)).toEqual([1, 2]);
    expect(defaultSpec(columns, rows)).toEqual({ type: "bar", x: 0, y: [1] });
    expect(defaultSpec(["note"], [["x"]])).toBeNull();
  });

  it("makes nice ticks that include zero", () => {
    expect(niceTicks(3, 97)).toEqual([0, 20, 40, 60, 80, 100]);
    expect(niceTicks(-15, 40)[0]).toBeLessThanOrEqual(-15);
  });

  it("draws grouped bars with the series cap and a warning past it", () => {
    const model = buildChart(columns, rows, { type: "bar", x: 0, y: [1, 2] });
    expect(model.bars.length).toBe(5); // one NULL skipped
    expect(model.seriesNames).toEqual(["orders", "revenue"]);
    expect(model.bars.every((bar) => bar.path.startsWith("M "))).toBeTrue();
    const capped = buildChart(["k", "a", "b", "c", "d"], [["x", 1, 2, 3, 4]], { type: "scatter", x: 1, y: [2, 3, 4] });
    expect(capped.dots.length).toBe(3);
    const tooMany = buildChart(["k", "a", "b", "c", "d", "e"], [["x", 1, 2, 3, 4, 5]], { type: "line", x: 0, y: [1, 2, 3, 4, 5] });
    expect(tooMany.seriesNames.length).toBe(4);
    expect(tooMany.warning).toContain("4 series");
  });

  it("folds pie slices past six into Other and ignores zero and negative values", () => {
    const many = Array.from({ length: 9 }, (_, i) => [`c${i}`, 9 - i] as unknown[]);
    many.push(["neg", -5], ["zero", 0]);
    const model = buildChart(["cat", "n"], many, { type: "pie", x: 0, y: [1] });
    expect(model.slices.length).toBe(MAX_PIE_SLICES + 1);
    expect(model.slices[model.slices.length - 1].label).toBe("Other");
    expect(model.slices[model.slices.length - 1].value).toBe(3 + 2 + 1);
    const total = model.slices.reduce((sum, s) => sum + s.share, 0);
    expect(total).toBeCloseTo(1, 6);
  });

  it("draws lines and an area closed to the baseline, skipping NULL gaps", () => {
    const model = buildChart(columns, rows, { type: "area", x: 0, y: [1] });
    expect(model.lines.length).toBe(1);
    expect(model.lines[0].area).toContain("Z");
    expect(model.dots.length).toBe(2);
  });
});
