import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { BehaviorSubject, of, throwError } from "rxjs";
import type { HisHopeLotDto } from "@his-hope/frontend-foundation/contracts";
import { LotsPageComponent } from "./lots-page.component";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

function lot(id: string, disposition = "Released"): HisHopeLotDto {
  return { id, sku: `SKU-${id}`, quantity: 10, uom: "kg", disposition, createdAt: "2026-12-01T00:00:00Z" } as unknown as HisHopeLotDto;
}

describe("LotsPageComponent lot list", () => {
  let getLotsPage: jasmine.Spy;

  function create() {
    const fixture = TestBed.createComponent(LotsPageComponent);
    fixture.detectChanges();
    return fixture.componentInstance;
  }

  beforeEach(() => {
    getLotsPage = jasmine.createSpy("getLotsPage");
    TestBed.configureTestingModule({
      imports: [LotsPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        {
          provide: ManufacturingApiService,
          useValue: { getLotsPage, getCrossEntityWorkflow: () => of(null) },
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

  it("reads the paged response: items, totalCount and the first lot selected", () => {
    getLotsPage.and.returnValue(of({ items: [lot("a"), lot("b")], totalCount: 120, page: 1, pageSize: 50 }));
    const page = create();

    expect(getLotsPage).toHaveBeenCalledWith(jasmine.objectContaining({ page: 1, pageSize: 50 }));
    expect(page.lots.map((item) => item.id)).toEqual(["a", "b"]);
    expect(page.totalLots).toBe(120);
    expect(page.selectedLotId).toBe("a");
    expect(page.loading).toBeFalse();
    expect(page.error).toBe("");
  });

  it("still accepts the legacy plain array from an older ManufacturingService", () => {
    getLotsPage.and.returnValue(of([lot("x"), lot("y"), lot("z")]));
    const page = create();

    expect(page.lots.map((item) => item.id)).toEqual(["x", "y", "z"]);
    expect(page.totalLots).toBe(3);
    expect(page.selectedLotId).toBe("x");
  });

  it("falls back to the item count when totalCount is missing and handles an empty body", () => {
    getLotsPage.and.returnValue(of({ items: [lot("only")] }));
    const page = create();
    expect(page.totalLots).toBe(1);

    getLotsPage.and.returnValue(of(null));
    page.loadLots();
    expect(page.lots).toEqual([]);
    expect(page.totalLots).toBe(0);
    expect(page.selectedLotId).toBe("");
  });

  it("keeps the selected lot when it is still on the page and passes the filter and search", () => {
    getLotsPage.and.returnValue(of({ items: [lot("a"), lot("b")], totalCount: 2 }));
    const page = create();
    page.onLotSelected("b");

    page.onLotQueryChange({ page: 2, pageSize: 0, search: "  mango " });
    expect(getLotsPage).toHaveBeenCalledWith({ page: 2, pageSize: 50, q: "mango", disposition: undefined });
    expect(page.selectedLotId).toBe("b");

    page.onDispositionChange("Quarantined");
    expect(getLotsPage.calls.mostRecent().args[0].disposition).toBe("Quarantined");
  });

  it("shows an error and stops loading when the request fails", () => {
    getLotsPage.and.returnValue(throwError(() => new Error("down")));
    const page = create();
    expect(page.loading).toBeFalse();
    expect(page.error).not.toBe("");
  });
});
