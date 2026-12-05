import { provideZonelessChangeDetection } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import {
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "./his-hope-data-table.component";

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
