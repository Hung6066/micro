import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter } from "@angular/router";
import { BehaviorSubject } from "rxjs";
import { ProcurementPageComponent } from "./procurement-page.component";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";

/** Path of a request after the API base, e.g. `/uoms`. */
function endpoint(url: string): string {
  return "/" + url.replace(/\?.*$/, "").split("/").filter(Boolean).pop();
}

describe("ProcurementPageComponent (lazy tabs)", () => {
  let http: HttpTestingController;
  let tenantKey$: BehaviorSubject<string | null>;

  beforeEach(() => {
    tenantKey$ = new BehaviorSubject<string | null>("manufacturing");
    TestBed.configureTestingModule({
      imports: [ProcurementPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        provideRouter([]),
        { provide: TenantContextService, useValue: { activeTenantKey$: tenantKey$, activeTenantLabel$: new BehaviorSubject<string | null>("Nacoms Food"), getActiveTenantKey: () => tenantKey$.value } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    // The test build has no manufacturing API URL; the real service builds its URLs from this base.
    spyOn(TestBed.inject(ManufacturingApiService) as unknown as { base: () => string }, "base").and.returnValue("http://api.test/api/v1/manufacturing");
  });

  afterEach(() => http.verify());

  /** Answers every open request with an empty list (paged or plain) and returns their endpoints. */
  function flushOpen(): string[] {
    const open = http.match(() => true);
    for (const request of open) request.flush(request.request.params.has("page") ? { items: [], totalCount: 0, page: 1, pageSize: 50 } : []);
    return open.map((request) => endpoint(request.request.url)).sort();
  }

  function create() {
    const fixture = TestBed.createComponent(ProcurementPageComponent);
    fixture.detectChanges();
    return fixture;
  }

  it("requests only the first tab (material requirements) on first open", () => {
    create();
    expect(flushOpen()).toEqual(["/material-requirements"]);
  });

  it("loads each tab's endpoints once, on first activation, and not again when switching back", () => {
    const fixture = create();
    flushOpen();
    const page = fixture.componentInstance;
    const open = (tab: Parameters<typeof page.tabs.select>[0]) => { page.tabs.select(tab); fixture.detectChanges(); return flushOpen(); };

    expect(open("facilities")).toEqual(["/facilities"]);
    expect(open("master-data")).toEqual(["/materials", "/uoms"]);
    expect(open("suppliers")).toEqual(["/suppliers"]);
    expect(open("rfqs")).toEqual(["/supplier-rfqs", "/suppliers"]);
    expect(open("purchase-orders")).toEqual(["/facilities", "/purchase-orders"]);
    expect(open("inbound-receipts")).toEqual(["/inbound-receipts"]);

    for (const tab of page.tabs.tabs) expect(open(tab)).withContext(tab).toEqual([]);
  });

  it("renders only the active tab panel body", () => {
    const fixture = create();
    flushOpen();
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const rendered = () => Array.from(root.querySelectorAll<HTMLElement>("hh-tab-panel")).map((panel) => panel.querySelector("section") !== null);
    expect(rendered()).toEqual([true, false, false, false, false, false, false]);

    root.querySelectorAll<HTMLButtonElement>("button[role=tab]")[5].click();
    fixture.detectChanges();
    flushOpen();
    fixture.detectChanges();
    expect(rendered()).toEqual([false, false, false, false, false, true, false]);
    expect(root.querySelector("[data-testid=procurement-workflow-reference]")).not.toBeNull();
  });

  it("reloads only the active tab when the tenant changes", () => {
    const fixture = create();
    flushOpen();
    fixture.componentInstance.tabs.select("inbound-receipts");
    flushOpen();

    tenantKey$.next("other-tenant");
    expect(flushOpen()).toEqual(["/inbound-receipts"]);
  });
});
