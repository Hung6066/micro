import { TestBed, fakeAsync, flushMicrotasks, tick } from "@angular/core/testing";
import { By } from "@angular/platform-browser";
import { HttpErrorResponse, provideHttpClient } from "@angular/common/http";
import { provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { BehaviorSubject, of, throwError } from "rxjs";
import type { HisHopeManufacturingDeviationDto } from "@his-hope/frontend-foundation/contracts";
import { DeviationsPageComponent } from "./deviations-page.component";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { ConcurrencyConflictNoticeComponent } from "../../core/components/concurrency-conflict-notice.component";

function deviation(id: string, rowVersion = "100"): HisHopeManufacturingDeviationDto {
  return {
    id, productionBatchId: "b1", type: "Quality", description: `Deviation ${id}`, impact: "Low", requestedBy: "qa",
    status: "Requested", createdAt: "2026-12-01T00:00:00Z", rowVersion,
  } as unknown as HisHopeManufacturingDeviationDto;
}

describe("DeviationsPageComponent (server-paged list, If-Match decisions)", () => {
  let getDeviationsPage: jasmine.Spy;
  let approveDeviation: jasmine.Spy;

  /** Opens the page on the "Deviation control" tab, where the list lives (it loads on first view). */
  function create() {
    const fixture = TestBed.createComponent(DeviationsPageComponent);
    fixture.detectChanges();
    fixture.componentInstance.tabs.select("list");
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => {
    getDeviationsPage = jasmine.createSpy("getDeviationsPage").and.returnValue(of({ items: [deviation("a"), deviation("b")], totalCount: 120, page: 1, pageSize: 50 }));
    approveDeviation = jasmine.createSpy("approveDeviation");
    TestBed.configureTestingModule({
      imports: [DeviationsPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        {
          provide: ManufacturingApiService,
          useValue: {
            getDeviationsPage,
            approveDeviation,
            getProductionBatches: () => of([]),
            getDeviationStatusHistory: () => of([]),
          },
        },
        {
          provide: TenantContextService,
          useValue: {
            activeTenantKey$: new BehaviorSubject<string | null>("manufacturing"),
            activeTenantLabel$: new BehaviorSubject<string | null>("Nacoms Food"),
          },
        },
      ],
    });
  });

  it("loads nothing for the first tab (Raise deviation) and the list once, when its tab is first shown", () => {
    const batches = spyOn(TestBed.inject(ManufacturingApiService), "getProductionBatches").and.callThrough();
    const fixture = TestBed.createComponent(DeviationsPageComponent);
    fixture.detectChanges();
    expect(getDeviationsPage).not.toHaveBeenCalled();
    expect(batches).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector("op-list-pager")).toBeNull();

    fixture.componentInstance.tabs.select("list");
    fixture.componentInstance.tabs.select("create");
    fixture.componentInstance.tabs.select("list");
    fixture.detectChanges();
    expect(getDeviationsPage).toHaveBeenCalledTimes(1);
    expect(batches).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.querySelector("op-list-pager")).not.toBeNull();
  });

  it("asks the API for page 1 (50 rows) and shows that page with the server total", () => {
    const fixture = create();
    const page = fixture.componentInstance;

    expect(getDeviationsPage).toHaveBeenCalledWith({ page: 1, pageSize: 50 });
    expect(page.deviationList.items().map((item) => item.id)).toEqual(["a", "b"]);
    expect(page.deviationList.total()).toBe(120);
    expect(page.deviationList.pageCount()).toBe(3);
    const pager: HTMLElement = fixture.nativeElement.querySelector("op-list-pager");
    expect(pager.textContent).toContain("1–2");
    expect(pager.textContent).toContain("120");
  });

  it("sends the search to the API as q from page 1 and moves through pages on the server", fakeAsync(() => {
    const fixture = create();
    const page = fixture.componentInstance;
    page.deviationList.goTo(3);
    expect(getDeviationsPage.calls.mostRecent().args[0]).toEqual({ page: 3, pageSize: 50 });

    const input: HTMLInputElement = fixture.nativeElement.querySelector("op-list-pager input[type=search]");
    input.value = "  BATCH-7 ";
    input.dispatchEvent(new Event("input"));
    tick(349);
    expect(getDeviationsPage.calls.mostRecent().args[0]).toEqual({ page: 3, pageSize: 50 });
    tick(1);
    expect(getDeviationsPage.calls.mostRecent().args[0]).toEqual({ page: 1, pageSize: 50, q: "BATCH-7" });
  }));

  it("still works against a ManufacturingService that answers the legacy array", () => {
    getDeviationsPage.and.returnValue(of([deviation("x"), deviation("y"), deviation("z")]));
    const page = create().componentInstance;
    expect(page.deviationList.items().length).toBe(3);
    expect(page.deviationList.total()).toBe(3);
    expect(page.deviationList.pageCount()).toBe(1);
  });

  it("approves with the version on screen and, on 409 concurrency_conflict, offers a reload instead of retrying", fakeAsync(() => {
    approveDeviation.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "concurrency_conflict", rowVersion: "101" } })));
    const fixture = create();
    const page = fixture.componentInstance;
    const target = page.deviationList.items()[0];

    void page.change(target, "approve");
    flushMicrotasks();
    fixture.detectChanges();

    expect(approveDeviation).toHaveBeenCalledOnceWith("a", "operator", undefined, target);
    expect(page.conflict).toBeTrue();
    const notice = fixture.debugElement.query(By.directive(ConcurrencyConflictNoticeComponent));
    expect(notice).not.toBeNull();

    getDeviationsPage.calls.reset();
    getDeviationsPage.and.returnValue(of({ items: [deviation("a", "101"), deviation("b")], totalCount: 120, page: 1, pageSize: 50 }));
    (notice.componentInstance as ConcurrencyConflictNoticeComponent).reload.emit();
    fixture.detectChanges();

    expect(getDeviationsPage).toHaveBeenCalledTimes(1);
    expect(approveDeviation).toHaveBeenCalledTimes(1);
    expect(page.conflict).toBeFalse();
    expect(page.deviationList.items()[0]).toEqual(jasmine.objectContaining({ rowVersion: "101" }));
    expect(fixture.debugElement.query(By.directive(ConcurrencyConflictNoticeComponent))).toBeNull();
  }));

  it("shows other decision errors as before, without the reload notice", fakeAsync(() => {
    approveDeviation.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { errorCode: "invalid_deviation_transition" } })));
    const fixture = create();
    const page = fixture.componentInstance;
    void page.change(page.deviationList.items()[0], "approve");
    flushMicrotasks();
    fixture.detectChanges();
    expect(page.conflict).toBeFalse();
    expect(page.actionError).not.toBe("");
    expect(fixture.debugElement.query(By.directive(ConcurrencyConflictNoticeComponent))).toBeNull();
  }));
});
