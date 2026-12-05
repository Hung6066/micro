import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter } from "@angular/router";
import { MisaSyncPageComponent } from "./misa-sync-page.component";

describe("MisaSyncPageComponent", () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [MisaSyncPageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideNoopAnimations(), provideRouter([])],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function open() {
    const fixture = TestBed.createComponent(MisaSyncPageComponent);
    fixture.detectChanges();
    http.expectOne((r) => r.url.endsWith("/admin/misa/status")).flush({
      enabled: true, syncFrom: "2026-12-05T00:00:00Z",
      amis: { enabled: true, configured: true, orgCompanyCode: "nacoms", branchConfigured: true, bankAccountConfigured: true, retailCustomerCode: "", shippingItemCode: "VC", saleWithOutward: false },
      meInvoice: { enabled: true, configured: false, taxCode: "1201671874", invSeries: "", sendEmail: false, includePersonalOrders: true },
      counts: { "amis:failed": 2 },
    });
    http.expectOne((r) => r.url.endsWith("/admin/misa/mappings")).flush({
      items: [
        { sku: "XOAI-300", productName: "Xoài 300", active: true, itemCode: "", itemName: "", unitName: "", stockCode: "", itemType: 1, saleAccount: "" },
        { sku: "OLD", productName: "Old", active: false, itemCode: "", itemName: "", unitName: "", stockCode: "", itemType: 1, saleAccount: "" },
      ],
    });
    http.expectOne((r) => r.url.endsWith("/admin/misa/items")).flush({ items: [], page: 1, hasMore: false });
    return fixture;
  }

  it("counts only active products without an AMIS code and reads status counts", () => {
    const page = open().componentInstance;
    expect(page.unmapped()).toBe(1);
    expect(page.count("amis:failed")).toBe(2);
    expect(page.count("meinvoice:done")).toBe(0);
  });

  it("copies unit, type, warehouse and revenue account from the picked AMIS item, then saves", () => {
    const fixture = open();
    const page = fixture.componentInstance;
    page.openMapping();
    http.expectOne((r) => r.url.endsWith("/admin/misa/amis-items")).flush({
      items: [{ code: "XOAI300", name: "Xoài sấy dẻo 300", unitName: "hũ", itemType: 1, saleAccount: "5112", stockCode: "TP" }],
    });

    page.drafts["XOAI-300"].itemCode = "xoai300";
    page.pick("XOAI-300", "xoai300");
    expect(page.drafts["XOAI-300"]).toEqual(jasmine.objectContaining({ itemName: "Xoài sấy dẻo 300", unitName: "hũ", saleAccount: "5112", stockCode: "TP" }));

    page.save(page.mappings()[0]);
    const put = http.expectOne((r) => r.method === "PUT" && r.url.endsWith("/admin/misa/mappings/XOAI-300"));
    expect(put.request.body.itemCode).toBe("xoai300");
    put.flush(null);
    expect(page.unmapped()).toBe(0);
  });
});
