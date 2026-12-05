import { TestBed } from "@angular/core/testing";
import { of, throwError } from "rxjs";
import { AuthService } from "./auth.service";
import { CommerceApiService } from "./commerce-api.service";
import { StorefrontService } from "./storefront.service";

describe("StorefrontService", () => {
  const publicItem = {
    id: "p1", sku: "S1", name: "Xoài sấy", description: "", listUnitPrice: 100000, minOrderQty: 1,
    supportsPrivateLabel: false, supportsExport: false, category: "mango", packSize: "", imageUrl: "",
    galleryImageUrls: [], salesUomCode: "PACK", foodLabel: null,
  };

  function setup(signedIn: boolean, buyerCatalogFails: boolean) {
    const api = {
      getProducts: jasmine.createSpy("getProducts").and.returnValue(
        buyerCatalogFails ? throwError(() => ({ status: 403 })) : of({ items: [] })),
      getPublicProducts: jasmine.createSpy("getPublicProducts").and.returnValue(of({ items: [publicItem] })),
    };
    TestBed.configureTestingModule({
      providers: [
        StorefrontService,
        { provide: CommerceApiService, useValue: api },
        { provide: AuthService, useValue: { checkAuth: () => of(signedIn), isAuthenticated$: of(signedIn) } },
      ],
    });
    return { service: TestBed.inject(StorefrontService), api };
  }

  it("shows the public catalog to a visitor", (done) => {
    const { service, api } = setup(false, false);
    service.products().subscribe((items) => {
      expect(items.map((item) => item.id)).toEqual(["p1"]);
      expect(api.getProducts).not.toHaveBeenCalled();
      done();
    });
  });

  it("falls back to the public catalog when the buyer catalog is refused", (done) => {
    const { service, api } = setup(true, true);
    service.products().subscribe({
      next: (items) => {
        expect(api.getProducts).toHaveBeenCalled();
        expect(items.map((item) => item.id)).toEqual(["p1"]);
        expect(items[0].tierPrice).toBeFalse();
        done();
      },
      error: done.fail,
    });
  });
});
