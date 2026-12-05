import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter } from "@angular/router";
import { BehaviorSubject } from "rxjs";
import { MasterDataPageComponent } from "./master-data-page.component";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";

/** Path of a request after the API base, e.g. `/uoms`. */
function endpoint(url: string): string {
  return "/" + url.replace(/\?.*$/, "").split("/").filter(Boolean).pop();
}

describe("MasterDataPageComponent (lazy tabs)", () => {
  let http: HttpTestingController;
  let tenantKey$: BehaviorSubject<string | null>;

  beforeEach(() => {
    tenantKey$ = new BehaviorSubject<string | null>("manufacturing");
    TestBed.configureTestingModule({
      imports: [MasterDataPageComponent],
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
    const fixture = TestBed.createComponent(MasterDataPageComponent);
    fixture.detectChanges();
    return fixture;
  }

  it("requests only the Products tab (products page + UOMs for its form) on first open", () => {
    create();
    expect(flushOpen()).toEqual(["/products", "/uoms"]);
  });

  it("loads a tab's endpoints once, on first activation, and not again when switching back", () => {
    const fixture = create();
    flushOpen();
    const page = fixture.componentInstance;

    page.tabs.select("locations");
    fixture.detectChanges();
    expect(flushOpen()).toEqual(["/facilities", "/storage-locations", "/warehouses"]);

    page.tabs.select("uoms");
    fixture.detectChanges();
    expect(flushOpen()).toEqual(["/uom-conversions", "/uoms"]);

    page.tabs.select("identifiers");
    fixture.detectChanges();
    expect(flushOpen()).toEqual(["/settings"]);

    page.tabs.select("products");
    page.tabs.select("locations");
    page.tabs.select("uoms");
    page.tabs.select("identifiers");
    fixture.detectChanges();
    expect(flushOpen()).toEqual([]);
  });

  it("renders only the active tab panel body", () => {
    const fixture = create();
    flushOpen();
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const panels = () => Array.from(root.querySelectorAll<HTMLElement>("hh-tab-panel"));
    expect(root.querySelector("op-list-pager")).not.toBeNull();
    expect(panels().map((panel) => panel.querySelector("section") !== null)).toEqual([true, false, false, false]);

    root.querySelectorAll<HTMLButtonElement>("button[role=tab]")[1].click();
    fixture.detectChanges();
    flushOpen();
    fixture.detectChanges();
    expect(root.querySelector("op-list-pager")).toBeNull();
    expect(panels().map((panel) => panel.querySelector("section") !== null)).toEqual([false, true, false, false]);
    expect(panels()[1].getAttribute("role")).toBe("tabpanel");
  });

  it("reloads only the active tab when the tenant changes", () => {
    const fixture = create();
    flushOpen();
    fixture.componentInstance.tabs.select("uoms");
    flushOpen();

    tenantKey$.next("other-tenant");
    expect(flushOpen()).toEqual(["/uom-conversions", "/uoms"]);
  });
});
