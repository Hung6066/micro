import {
  Component,
  provideZonelessChangeDetection,
  signal,
} from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { By } from "@angular/platform-browser";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
  HisHopeDataTableMobilePresentation,
} from "./his-hope-data-table.component";
import { HisHopeViewportService } from "@his-hope/frontend-foundation/ui/shell";

describe("HisHopeDataTableComponent row keys and column resize", () => {
  const column: HisHopeDataTableColumn = { key: "name", label: "Name" };

  function create() {
    TestBed.configureTestingModule({
      imports: [HisHopeDataTableComponent],
      providers: [provideZonelessChangeDetection()],
    });
    const fixture = TestBed.createComponent(HisHopeDataTableComponent);
    fixture.componentRef.setInput("columns", [column]);
    fixture.componentRef.setInput("urlSync", false);
    return fixture;
  }

  it("uses rowKey (name or function), then id/key, then object identity", () => {
    const fixture = create();
    const table = fixture.componentInstance;

    expect(table.rowKeyValue({ id: 7, name: "a" })).toBe("7");
    expect(table.rowKeyValue({ key: "k-1", name: "a" })).toBe("k-1");

    const anonymous = { name: "same" };
    const twin = { name: "same" };
    expect(table.rowKeyValue(anonymous)).toBe(table.rowKeyValue(anonymous));
    expect(table.rowKeyValue(anonymous)).not.toBe(table.rowKeyValue(twin));
    expect(table.rowKeyValue(anonymous)).not.toContain("same");

    fixture.componentRef.setInput("rowKey", "code");
    expect(table.rowKeyValue({ id: 1, code: "LOT-9" })).toBe("LOT-9");
    expect(table.rowKeyValue({ id: 1 })).toBe("1");

    fixture.componentRef.setInput(
      "rowKey",
      (row: Record<string, unknown>) => `${row["a"]}:${row["b"]}`,
    );
    expect(table.rowKeyValue({ a: 1, b: 2 })).toBe("1:2");
  });

  it("listens to document pointer events only while a column resize is in progress", async () => {
    const fixture = create();
    await fixture.whenStable();
    const table = fixture.componentInstance;
    const added = spyOn(document, "addEventListener").and.callThrough();
    const removed = spyOn(document, "removeEventListener").and.callThrough();
    const emitted: Array<{ key: string; width: number }> = [];
    table.columnResizeChange.subscribe((event) => emitted.push(event));

    document.dispatchEvent(new PointerEvent("pointermove", { clientX: 500 }));
    expect(table.columnWidth(column)).toBeNull();

    table.beginColumnResize(
      new PointerEvent("pointerdown", { clientX: 100, cancelable: true }),
      column,
    );
    const types = added.calls.allArgs().map(([type]) => type);
    expect(types).toContain("pointermove");
    expect(types).toContain("pointerup");

    document.dispatchEvent(new PointerEvent("pointermove", { clientX: 140 }));
    expect(table.columnWidth(column)).toBe(200);

    document.dispatchEvent(new PointerEvent("pointerup"));
    expect(emitted).toEqual([{ key: "name", width: 200 }]);
    expect(removed.calls.allArgs().map(([type]) => type)).toContain(
      "pointermove",
    );

    document.dispatchEvent(new PointerEvent("pointermove", { clientX: 400 }));
    expect(table.columnWidth(column)).toBe(200);
  });
});

@Component({
  standalone: true,
  imports: [HisHopeDataTableComponent, HisHopeDataTableCellDirective],
  template: `<hh-data-table
    [columns]="columns"
    [rows]="rows()"
    [urlSync]="false"
    [selection]="true"
    [mobilePresentation]="presentation()"
    ><ng-template hhDataTableCell="name" let-row let-value="value"
      ><b class="custom-name">{{ value }}!</b></ng-template
    ></hh-data-table
  >`,
})
class TableHostComponent {
  readonly columns: HisHopeDataTableColumn[] = [
    { key: "name", label: "Name", sortable: true },
    { key: "createdAt", label: "Created", format: "date", sortable: true },
  ];
  readonly rows = signal<Record<string, unknown>[]>([
    { id: 1, name: "Bravo", createdAt: "2026-02-01T00:00:00Z" },
    { id: 2, name: "Alpha", createdAt: "2026-01-01T00:00:00Z" },
    { id: 3, name: "Charlie", createdAt: "2026-03-01T00:00:00Z" },
  ]);
  readonly presentation = signal<HisHopeDataTableMobilePresentation>("auto");
}

describe("HisHopeDataTableComponent rendering", () => {
  function create(compact: boolean) {
    const compactState = signal(compact);
    TestBed.configureTestingModule({
      imports: [TableHostComponent],
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: HisHopeViewportService,
          useValue: {
            compact: compactState.asReadonly(),
            mediumOrSmaller: compactState.asReadonly(),
            matches: () => compactState.asReadonly(),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(TableHostComponent);
    fixture.detectChanges();
    const debug = fixture.debugElement.query(
      By.directive(HisHopeDataTableComponent),
    );
    return {
      fixture,
      compactState,
      table: debug.componentInstance as HisHopeDataTableComponent,
      element: debug.nativeElement as HTMLElement,
    };
  }
  const bodyNames = (element: HTMLElement) =>
    Array.from(element.querySelectorAll("tbody tr td:nth-child(2)")).map(
      (cell) => cell.textContent?.trim(),
    );

  it("renders only the table on wide viewports and only cards on compact ones", async () => {
    const { fixture, compactState, element } = create(false);
    expect(element.querySelector("table")).not.toBeNull();
    expect(element.querySelector(".hh-data-table__mobile-list")).toBeNull();

    compactState.set(true);
    await fixture.whenStable();
    expect(element.querySelector("table")).toBeNull();
    expect(
      element.querySelectorAll(".hh-data-table__mobile-item").length,
    ).toBe(3);
    expect(
      element.querySelector(".hh-data-table__mobile-item strong")?.textContent,
    ).toBe("Bravo");

    fixture.componentInstance.presentation.set("table");
    await fixture.whenStable();
    expect(element.querySelector("table")).not.toBeNull();
    expect(element.querySelector(".hh-data-table__mobile-list")).toBeNull();
  });

  it("switches compact cards to the table while printing", () => {
    const { element } = create(true);
    expect(element.querySelector("table")).toBeNull();

    window.dispatchEvent(new Event("beforeprint"));
    expect(element.querySelector("table")).not.toBeNull();
    expect(element.querySelector(".hh-data-table__mobile-list")).toBeNull();

    window.dispatchEvent(new Event("afterprint"));
    expect(element.querySelector("table")).toBeNull();
    expect(element.querySelector(".hh-data-table__mobile-list")).not.toBeNull();
  });

  it("formats cells once and re-sorts only when the sort changes", async () => {
    const { fixture, table, element } = create(false);
    const formatDate = spyOn(
      TestBed.inject(HisHopeI18nService),
      "formatDate",
    ).and.callThrough();
    const pageSlices = spyOn(table.rows(), "slice").and.callThrough();

    for (let pass = 0; pass < 5; pass++) fixture.detectChanges();
    expect(formatDate).not.toHaveBeenCalled();
    expect(pageSlices).not.toHaveBeenCalled();
    expect(bodyNames(element)).toEqual(["Bravo!", "Alpha!", "Charlie!"]);

    table.sortBy("name");
    await fixture.whenStable();
    expect(bodyNames(element)).toEqual(["Alpha!", "Bravo!", "Charlie!"]);
    table.sortBy("name");
    await fixture.whenStable();
    expect(bodyNames(element)).toEqual(["Charlie!", "Bravo!", "Alpha!"]);
    // Sorting reorders rows; display strings are recomputed only for the new
    // order, not on every pass.
    formatDate.calls.reset();
    for (let pass = 0; pass < 5; pass++) fixture.detectChanges();
    expect(formatDate).not.toHaveBeenCalled();

    fixture.componentInstance.rows.set([
      { id: 9, name: "Zulu", createdAt: "2026-04-01T00:00:00Z" },
    ]);
    await fixture.whenStable();
    expect(bodyNames(element)).toEqual(["Zulu!"]);
    expect(formatDate).toHaveBeenCalledTimes(1);
  });

  it("reflects row and select-all selection in the rendered checkboxes", async () => {
    const { fixture, table, element } = create(false);
    const emitted: number[] = [];
    table.selectionChange.subscribe((rows) => emitted.push(rows.length));
    const rowBoxes = () =>
      Array.from(
        element.querySelectorAll<HTMLInputElement>(
          "tbody td.hh-data-table__select input",
        ),
      ).map((box) => box.checked);
    const header = () =>
      element.querySelector<HTMLInputElement>(
        "thead th.hh-data-table__select input",
      )!.checked;

    table.toggleRow(table.rows()[1]);
    await fixture.whenStable();
    expect(rowBoxes()).toEqual([false, true, false]);
    expect(header()).toBeFalse();
    expect(table.hasSelection()).toBeTrue();

    table.toggleAll();
    await fixture.whenStable();
    expect(rowBoxes()).toEqual([true, true, true]);
    expect(header()).toBeTrue();
    expect(element.querySelector(".hh-data-table__selection")?.textContent).toContain("3 selected");

    table.toggleAll();
    await fixture.whenStable();
    expect(rowBoxes()).toEqual([false, false, false]);
    expect(table.hasSelection()).toBeFalse();
    expect(emitted).toEqual([1, 3, 0]);
  });
});
