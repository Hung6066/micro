import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { ResultGridComponent, cellText, sortRows } from "./result-grid.component";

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
    grid.ngOnChanges();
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
});
