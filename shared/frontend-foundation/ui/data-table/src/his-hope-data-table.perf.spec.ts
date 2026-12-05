import {
  ChangeDetectorRef,
  Component,
  provideZonelessChangeDetection,
  signal,
} from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { By } from "@angular/platform-browser";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "./his-hope-data-table.component";
import { HisHopeViewportService } from "@his-hope/frontend-foundation/ui/shell";

/**
 * Benchmark harness for the data table's render cost: 200 rows x 10 columns
 * (two date columns). Logs timings; asserts only deterministic work counts.
 */
const ROWS = 200;
const PASSES = 200;

const COLUMNS: HisHopeDataTableColumn[] = [
  { key: "code", label: "Code", sortable: true },
  { key: "name", label: "Name", sortable: true },
  { key: "status", label: "Status", status: true },
  { key: "createdAt", label: "Created", format: "date", sortable: true },
  { key: "updatedAt", label: "Updated", format: "dateTime" },
  { key: "quantity", label: "Quantity", format: "number", sortable: true },
  { key: "site", label: "Site" },
  { key: "owner", label: "Owner" },
  { key: "note", label: "Note" },
  { key: "category", label: "Category" },
];

function makeRows(): Record<string, unknown>[] {
  return Array.from({ length: ROWS }, (_, index) => ({
    id: `row-${index}`,
    code: `C-${(ROWS - index) * 7919 % 1000}`,
    name: `Item ${index}`,
    status: index % 3 ? "active" : "inactive",
    createdAt: new Date(2026, 0, 1 + (index % 300)).toISOString(),
    updatedAt: new Date(2026, 5, 1 + (index % 28), index % 24).toISOString(),
    quantity: (index * 37) % 500,
    site: `Site ${index % 5}`,
    owner: `Owner ${index % 11}`,
    note: `Note ${index}`,
    category: `Cat ${index % 4}`,
  }));
}

@Component({
  standalone: true,
  imports: [HisHopeDataTableComponent],
  template: `<hh-data-table
    [columns]="columns"
    [rows]="rows()"
    [pageSize]="200"
    [urlSync]="false"
    [selection]="true"
    [mobilePresentation]="'list'"
  />`,
})
class BenchHostComponent {
  readonly columns = COLUMNS;
  readonly rows = signal(makeRows());
}

function setup(compact: boolean) {
  TestBed.configureTestingModule({
    imports: [BenchHostComponent],
    providers: [
      provideZonelessChangeDetection(),
      {
        provide: HisHopeViewportService,
        useValue: {
          compact: signal(compact).asReadonly(),
          mediumOrSmaller: signal(compact).asReadonly(),
          matches: () => signal(compact).asReadonly(),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(BenchHostComponent);
  fixture.detectChanges();
  const debug = fixture.debugElement.query(By.directive(HisHopeDataTableComponent));
  const table = debug.componentInstance as HisHopeDataTableComponent;
  // The table's own ChangeDetectorRef refreshes its view even when OnPush has
  // nothing dirty: this is what every pass that reaches the table costs.
  const cdr = debug.injector.get(ChangeDetectorRef);
  const i18n = TestBed.inject(HisHopeI18nService);
  return { fixture, table, cdr, i18n, element: debug.nativeElement as HTMLElement };
}

function time(run: () => void): number {
  const start = performance.now();
  run();
  return performance.now() - start;
}

describe("HisHopeDataTableComponent benchmark (200 rows x 10 columns)", () => {
  it("measures change detection, sorting and DOM size", () => {
    const desktop = setup(false);
    const nodesDesktop = desktop.element.querySelectorAll("*").length;
    const formatDate = spyOn(desktop.i18n, "formatDate").and.callThrough();

    // Warm up.
    for (let i = 0; i < 20; i++) desktop.cdr.detectChanges();
    formatDate.calls.reset();
    const idleMs = time(() => {
      for (let i = 0; i < PASSES; i++) desktop.cdr.detectChanges();
    });
    const idleFormats = formatDate.calls.count();

    desktop.table.sortBy("code");
    desktop.cdr.detectChanges();
    formatDate.calls.reset();
    const idleSortedMs = time(() => {
      for (let i = 0; i < PASSES; i++) desktop.cdr.detectChanges();
    });

    const sortRuns = 20;
    const sortMs = time(() => {
      for (let i = 0; i < sortRuns; i++) {
        desktop.table.sortBy(i % 2 ? "createdAt" : "quantity");
        desktop.cdr.detectChanges();
      }
    });
    const desktopHasTable = !!desktop.element.querySelector("table");
    const desktopHasCards = !!desktop.element.querySelector(".hh-data-table__mobile-list");
    TestBed.resetTestingModule();

    const compact = setup(true);
    const nodesCompact = compact.element.querySelectorAll("*").length;

    // eslint-disable-next-line no-console
    console.log(
      `[hh-data-table bench] ${PASSES} idle CD passes: ${idleMs.toFixed(1)} ms ` +
        `(${(idleMs / PASSES).toFixed(3)} ms/pass, ${idleFormats} formatDate calls); ` +
        `${PASSES} idle passes with an active sort: ${idleSortedMs.toFixed(1)} ms; ` +
        `apply sort + render: ${(sortMs / sortRuns).toFixed(2)} ms avg over ${sortRuns}; ` +
        `DOM nodes desktop=${nodesDesktop} compact=${nodesCompact}`,
    );
    // Idle passes must not re-run column formatting (it is computed once).
    expect(idleFormats).toBe(0);
    // Exactly one layout is in the DOM.
    expect(desktopHasTable).toBeTrue();
    expect(desktopHasCards).toBeFalse();
    expect(compact.element.querySelector("table")).toBeNull();
    expect(compact.element.querySelectorAll(".hh-data-table__mobile-item").length).toBe(ROWS);
  });
});
