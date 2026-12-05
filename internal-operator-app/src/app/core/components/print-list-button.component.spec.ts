import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { BehaviorSubject, Observable, of } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import type { HisHopeCapaDto } from "@his-hope/frontend-foundation/contracts";
import { operatorPrintTranslations } from "../i18n/operator-print-translations";
import { MANUFACTURING_PRINT_API_URL, OPERATOR_PRINT_DIALOG, OperatorPrintService, PrintLogResult } from "../print/operator-print.service";
import { PrintDocument } from "../print/print-document.component";
import { TenantContextService } from "../services/tenant-context.service";
import { OperatorPermissionService } from "../services/operator-permission.service";
import { ManufacturingPage, ManufacturingPageRequest } from "../utils/server-paged-list";
import { PrintListButtonComponent } from "./print-list-button.component";

const API = "https://api.test/api/v1/manufacturing";

function capa(index: number): HisHopeCapaDto {
  return {
    id: `c${index}`, tenantKey: "nacoms", deviationId: null, supplierId: null, title: `CAPA ${index}`, problemDescription: "Foreign body",
    rootCause: "Sieve", correctiveAction: "Replace sieve", preventiveAction: "Weekly check", owner: "qa", status: "Open",
    dueAt: null, createdAt: "2026-12-01T00:00:00Z", closedAt: null,
  };
}

describe("PrintListButtonComponent (Print / PDF of a filtered list)", () => {
  let http: HttpTestingController;
  let printed: PrintDocument[];
  let requests: ManufacturingPageRequest[];
  let toastError: jasmine.Spy;

  function source(total: number) {
    return (request: ManufacturingPageRequest): Observable<ManufacturingPage<HisHopeCapaDto>> => {
      requests.push(request);
      const start = (request.page - 1) * request.pageSize;
      const count = Math.max(0, Math.min(request.pageSize, total - start));
      return of({ items: Array.from({ length: count }, (_, i) => capa(start + i + 1)), totalCount: total, page: request.page, pageSize: request.pageSize });
    };
  }

  function create(total: number, inputs: { filters?: Record<string, string | undefined>; search?: string } = {}) {
    const fixture = TestBed.createComponent(PrintListButtonComponent);
    fixture.componentRef.setInput("list", "capas");
    fixture.componentRef.setInput("permission", "manufacturing.quality.inspect");
    fixture.componentRef.setInput("source", source(total));
    fixture.componentRef.setInput("filters", inputs.filters ?? null);
    fixture.componentRef.setInput("search", inputs.search ?? null);
    fixture.detectChanges();
    return fixture;
  }

  function log(rowCount: number, truncated: boolean): PrintLogResult {
    return { auditEventId: "audit-7", list: "capas", format: "print", tenantKey: "nacoms", actor: "qa.mai", recordedAt: "2026-12-04T07:05:00Z", rowCount, truncated };
  }

  beforeEach(() => {
    printed = [];
    requests = [];
    toastError = jasmine.createSpy("toast.error");
    TestBed.configureTestingModule({
      imports: [PrintListButtonComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        { provide: MANUFACTURING_PRINT_API_URL, useValue: API },
        { provide: OPERATOR_PRINT_DIALOG, useValue: () => undefined },
        { provide: HisHopeToastService, useValue: { error: toastError } },
        { provide: OperatorPermissionService, useValue: { canAny: () => true } },
        { provide: TenantContextService, useValue: { activeTenantLabel$: new BehaviorSubject<string | null>("Nacoms Food") } },
      ],
    });
    const i18n = TestBed.inject(HisHopeI18nService);
    for (const [locale, translations] of Object.entries(operatorPrintTranslations)) i18n.registerTranslations(locale, translations);
    i18n.setLocale("vi-VN", false);
    spyOn(TestBed.inject(OperatorPrintService), "print").and.callFake((doc: PrintDocument) => { printed.push(doc); });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it("shows a translated Print / PDF button", () => {
    const fixture = create(1);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain("In / PDF");
  });

  it("reads every page with the filters on screen, logs the print, then prints all rows", () => {
    const fixture = create(230, { filters: { status: "Open", empty: "" }, search: " sieve " });

    fixture.componentInstance.print();

    expect(requests).toEqual([{ page: 1, pageSize: 200, q: "sieve" }, { page: 2, pageSize: 200, q: "sieve" }]);
    expect(printed.length).withContext("nothing is printed before the audit row exists").toBe(0);
    const request = http.expectOne(`${API}/exports/capas/print-log`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toEqual({ filters: { status: "Open", q: "sieve" }, rowCount: 230, truncated: false });
    request.flush(log(230, false));

    expect(printed.length).toBe(1);
    const doc = printed[0];
    expect(doc.title).toBe("CAPA");
    expect(doc.notes).toEqual([]);
    expect(doc.sections[0].rows.length).toBe(230);
    expect(doc.sections[0].columns[0]).toBe("Tiêu đề");
    expect(doc.sections[0].rows[0][0]).toBe("CAPA 1");
    const fields = Object.fromEntries(doc.fields.map((field) => [field.label, field.value]));
    expect(fields["Công ty"]).toBe("Nacoms Food");
    expect(fields["Người in"]).toBe("qa.mai");
    expect(fields["Bộ lọc"]).toBe("Trạng thái: Open; Tìm kiếm: sieve");
    expect(fields["Số dòng"]).toBe("230");
    expect(doc.footer).toContain("audit-7");
    expect(fixture.componentInstance.busy()).toBeFalse();
  });

  it("caps a long list at 5,000 rows and says so on the printout", () => {
    const fixture = create(7_000);

    fixture.componentInstance.print();

    expect(requests.length).toBe(25);
    const request = http.expectOne(`${API}/exports/capas/print-log`);
    expect(request.request.body).toEqual({ filters: {}, rowCount: 5000, truncated: true });
    request.flush(log(5000, true));

    const doc = printed[0];
    expect(doc.sections[0].rows.length).toBe(5000);
    expect(doc.notes.length).toBe(1);
    expect(doc.notes[0]).toContain("5000");
    expect(doc.notes[0]).toContain("7000");
    expect(doc.notes[0]).toContain("Xuất CSV");
    const fields = Object.fromEntries(doc.fields.map((field) => [field.label, field.value]));
    expect(fields["Số dòng"]).toBe("5000 trên 7000");
    expect(fields["Bộ lọc"]).toBe("Không có (toàn bộ danh sách)");
  });

  it("does not print when the print cannot be logged", () => {
    const fixture = create(3);

    fixture.componentInstance.print();
    http.expectOne(`${API}/exports/capas/print-log`).flush({ errorCode: "forbidden" }, { status: 403, statusText: "Forbidden" });

    expect(printed.length).toBe(0);
    expect(toastError).toHaveBeenCalledTimes(1);
    expect(fixture.componentInstance.busy()).toBeFalse();
  });

  it("ignores a second click while the first print is collecting", () => {
    const fixture = create(3);
    fixture.componentInstance.print();
    fixture.componentInstance.print();
    expect(requests.length).toBe(1);
    http.expectOne(`${API}/exports/capas/print-log`).flush(log(3, false));
  });
});
