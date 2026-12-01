import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { MAX_COLUMN_WIDTH, MIN_COLUMN_WIDTH, ResultGridComponent, cellFullText, cellText, initialWidths, sortRows } from "./result-grid.component";

describe("ResultGridComponent", () => {
  function setup(columns: string[], rows: unknown[][]) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [ResultGridComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: HisHopeI18nService, useValue: { t: (_k: string, f?: string) => f ?? _k, locale: () => "en" } },
      ],
    }).overrideComponent(ResultGridComponent, { set: { template: "" } });
    const grid = TestBed.createComponent(ResultGridComponent).componentInstance;
    grid.columns = columns;
    grid.rows = rows;
    grid.ngOnChanges({});
    return grid;
  }

  it("sorts numbers numerically with NULL last in both directions", () => {
    const rows = [[10], [null], [2], [33]];
    expect(sortRows(rows, 0, 1).map((r) => r[0])).toEqual([2, 10, 33, null]);
    expect(sortRows(rows, 0, -1).map((r) => r[0])).toEqual([33, 10, 2, null]);
  });

  it("filters, sorts and copies the selected range as TSV", () => {
    const grid = setup(["id", "email"], [[3, "c@x"], [1, "•••"], [2, null]]);
    grid.sortBy(0);
    expect(grid.view.map((r) => r[0])).toEqual([1, 2, 3]);
    grid.select(0, 0, new MouseEvent("mousedown"));
    grid.select(1, 1, new MouseEvent("mousedown", { shiftKey: true }));
    expect(grid.isSelected(1, 0)).toBeTrue();
    expect(grid.selectionTsv()).toBe("id\temail\n1\t•••\n2\t");
    grid.setFilter("c@");
    expect(grid.view).toEqual([[3, "c@x"]]);
  });

  it("shows NULL distinctly from the text 'NULL'-like values", () => {
    expect(cellText(null)).toBe("NULL");
    expect(cellText({ a: 1 })).toBe('{"a":1}');
    expect(cellText(0)).toBe("0");
  });

  it("opens the full value of a cell, resizes columns within bounds and keeps widths when more rows arrive", () => {
    const key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGVyeWxvbmdrZXl0aGF0aXN0cnVuY2F0ZWQ= ops@k3s";
    const grid = setup(["id", "public_key", "meta"], [[1, key, { a: 1 }], [2, null, null]]);
    grid.openDetail(0, 1);
    expect(grid.detail).toEqual(jasmine.objectContaining({ column: "public_key", text: key, row: 0 }));
    grid.openDetail(0, 2);
    expect(grid.detail!.text).toBe(JSON.stringify({ a: 1 }, null, 2));
    grid.closeDetail();
    expect(grid.detail).toBeNull();

    grid.setWidth(1, 10);
    expect(grid.widths[1]).toBe(MIN_COLUMN_WIDTH);
    grid.setWidth(1, 99_999);
    expect(grid.widths[1]).toBe(MAX_COLUMN_WIDTH);
    grid.autoSize(1);
    expect(grid.widths[1]).toBeGreaterThan(key.length * 7);

    const widths = [...grid.widths];
    grid.rows = [...grid.rows, [3, "x", null]];
    grid.ngOnChanges({});
    expect(grid.widths).toEqual(widths);
  });

  it("starts columns wide enough for their values and shows NULL in the detail", () => {
    const [narrow, wide] = initialWidths(["id", "description"], [[1, "a".repeat(80)]]);
    expect(wide).toBeGreaterThan(narrow);
    expect(cellFullText(null)).toBe("NULL");
  });
});
