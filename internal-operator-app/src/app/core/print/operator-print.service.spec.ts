import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { Observable, of } from "rxjs";
import { ManufacturingPage, ManufacturingPageRequest, toManufacturingPage } from "../utils/server-paged-list";
import {
  CollectedRows,
  MANUFACTURING_PRINT_API_URL,
  MAX_PRINT_ROWS,
  OPERATOR_PRINT_DIALOG,
  OperatorPrintService,
  PrintLogResult,
} from "./operator-print.service";
import { PrintDocument } from "./print-document.component";

const API = "https://api.test/api/v1/manufacturing";

/** A server-paged list of `total` numbered rows that records every request. */
function pagedList(total: number) {
  const requests: ManufacturingPageRequest[] = [];
  const fetch = (request: ManufacturingPageRequest): Observable<ManufacturingPage<{ id: string }>> => {
    requests.push(request);
    const pageSize = Math.min(request.pageSize, 200);
    const start = (request.page - 1) * pageSize;
    const items = Array.from({ length: Math.max(0, Math.min(pageSize, total - start)) }, (_, i) => ({ id: `row-${start + i + 1}` }));
    return of({ items, totalCount: total, page: request.page, pageSize });
  };
  return { fetch, requests };
}

function collect<T>(source: Observable<CollectedRows<T>>): CollectedRows<T> {
  let result: CollectedRows<T> | undefined;
  source.subscribe((value) => (result = value));
  if (!result) throw new Error("collectAll did not complete synchronously");
  return result;
}

describe("OperatorPrintService", () => {
  let service: OperatorPrintService;
  let http: HttpTestingController;
  let dialog: jasmine.Spy;

  beforeEach(() => {
    dialog = jasmine.createSpy("print dialog");
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: MANUFACTURING_PRINT_API_URL, useValue: API },
        { provide: OPERATOR_PRINT_DIALOG, useValue: dialog },
      ],
    });
    service = TestBed.inject(OperatorPrintService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    service.cleanup();
    http.verify();
  });

  it("reads every page of the filtered list with the same search, 200 rows at a time", () => {
    const list = pagedList(450);

    const rows = collect(service.collectAll(list.fetch, "  LOT-7 "));

    expect(list.requests).toEqual([
      { page: 1, pageSize: 200, q: "LOT-7" },
      { page: 2, pageSize: 200, q: "LOT-7" },
      { page: 3, pageSize: 200, q: "LOT-7" },
    ]);
    expect(rows.items.length).toBe(450);
    expect(rows.items[449]).toEqual({ id: "row-450" });
    expect(rows.totalCount).toBe(450);
    expect(rows.truncated).toBeFalse();
  });

  it(`stops at ${MAX_PRINT_ROWS} rows and reports the list as truncated`, () => {
    const list = pagedList(12_345);

    const rows = collect(service.collectAll(list.fetch));

    expect(list.requests.length).toBe(MAX_PRINT_ROWS / 200);
    expect(list.requests.every((request) => request.q === undefined)).toBeTrue();
    expect(rows.items.length).toBe(MAX_PRINT_ROWS);
    expect(rows.items[MAX_PRINT_ROWS - 1]).toEqual({ id: `row-${MAX_PRINT_ROWS}` });
    expect(rows.totalCount).toBe(12_345);
    expect(rows.truncated).toBeTrue();
  });

  it("asks once when the API answers the legacy array (everything in one page)", () => {
    let calls = 0;
    const legacy = (request: ManufacturingPageRequest) => {
      calls++;
      const array = Array.from({ length: 230 }, (_, i) => ({ id: `legacy-${i}` }));
      return of(toManufacturingPage(array, request));
    };

    const rows = collect(service.collectAll(legacy));

    expect(calls).toBe(1);
    expect(rows.items.length).toBe(230);
    expect(rows.truncated).toBeFalse();
  });

  it("stops on an empty list after one request", () => {
    const list = pagedList(0);
    const rows = collect(service.collectAll(list.fetch));
    expect(list.requests.length).toBe(1);
    expect(rows).toEqual({ items: [], totalCount: 0, truncated: false });
  });

  it("logs a list print at /exports/{list}/print-log with the filters and row count", () => {
    let result: PrintLogResult | undefined;
    service.logPrint({ list: "capas" }, { filters: { status: "Open", q: "CAPA-1" }, rowCount: 5000, truncated: true }).subscribe((log) => (result = log));

    const request = http.expectOne(`${API}/exports/capas/print-log`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toEqual({ filters: { status: "Open", q: "CAPA-1" }, rowCount: 5000, truncated: true });
    const log: PrintLogResult = { auditEventId: "a1", list: "capas", format: "print", tenantKey: "t", actor: "qa", recordedAt: "2026-12-04T08:00:00Z", rowCount: 5000, truncated: true };
    request.flush(log);
    expect(result).toEqual(log);
  });

  it("logs a recall report print under the lot", () => {
    service.logPrint({ recallLotId: "lot/1" }, { filters: { lotCode: "L-1" }, rowCount: 3, truncated: false }).subscribe();
    const request = http.expectOne(`${API}/lots/lot%2F1/recall-report/print-log`);
    expect(request.request.body.rowCount).toBe(3);
    request.flush({});
  });

  it("mounts the document under <body>, hides the app while printing and cleans up after printing", () => {
    const doc: PrintDocument = {
      title: "Lot recall report", fields: [{ label: "Lot", value: "L-1" }], notes: [], signatures: [], footer: "audit a1",
      sections: [{ title: "Input lots", columns: ["Lot", "Qty"], rows: [["RM-1", "5 kg"]], emptyText: "None" }],
    };
    dialog.and.callFake(() => {
      const mounted = document.body.querySelector(":scope > op-print-document");
      expect(mounted).withContext("document mounted when the dialog opens").not.toBeNull();
      expect(document.body.classList).toContain("op-printing");
      expect(mounted!.querySelector("h1")!.textContent).toContain("Lot recall report");
      expect(mounted!.querySelector("thead th")!.textContent).toContain("Lot");
      expect(mounted!.querySelector("tbody td")!.textContent).toContain("RM-1");
    });

    service.print(doc);
    expect(dialog).toHaveBeenCalledTimes(1);

    window.dispatchEvent(new Event("afterprint"));
    expect(document.body.querySelector(":scope > op-print-document")).toBeNull();
    expect(document.body.classList).not.toContain("op-printing");
  });
});
