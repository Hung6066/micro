import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { of } from "rxjs";
import { RecallPageComponent } from "./recall-page.component";
import { RecallApiService, RecallReport } from "./recall-api.service";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { OperatorPermissionService } from "../../core/services/operator-permission.service";

function report(shipments: RecallReport["shipments"], shipped?: Partial<RecallReport["totals"]>): RecallReport {
  return {
    tenantKey: "manufacturing",
    lot: {
      lotId: "lot-1", sku: "SAUCE-1KG", lotCode: "L-2026-001", lotType: "FinishedGood", disposition: "Released", qualityStatus: "Passed",
      quantityOnHand: 18, uom: "kg", manufacturedOn: null, bestBefore: null, receivedAt: null, sourceLotCode: null,
    },
    oneStepBack: { producedBy: [], inputLots: [], supplierReceipts: [] },
    oneStepForward: { outputLots: [], productionBatches: [] },
    customerOrders: [],
    downstreamImpact: [],
    shipments,
    totals: {
      uom: "kg", quantityProduced: 30, quantityConsumedInProduction: 0, quantityInStock: 18, quantityAllocated: 0,
      inputLotCount: 0, outputLotCount: 0, supplierCount: 0, downstreamLotCount: 0, customerOrderCount: 0, ...shipped,
    },
    generatedAt: "2026-12-04T08:00:00Z",
    generatedBy: "qa.lead",
  };
}

describe("RecallPageComponent shipped section", () => {
  let reportSpy: jasmine.Spy;

  function render(value: RecallReport): HTMLElement {
    reportSpy.and.returnValue(of(value));
    const fixture = TestBed.createComponent(RecallPageComponent);
    fixture.detectChanges();
    fixture.componentInstance.lotId.set("lot-1");
    fixture.componentInstance.loadReport();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  beforeEach(() => {
    reportSpy = jasmine.createSpy("report");
    TestBed.configureTestingModule({
      imports: [RecallPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        { provide: RecallApiService, useValue: { report: reportSpy, drills: () => of([]) } },
        { provide: ManufacturingApiService, useValue: { getLots: () => of([]) } },
        { provide: OperatorPermissionService, useValue: { canAny: () => true } },
      ],
    });
  });

  it("lists what was shipped to each customer and the shipped KPIs", () => {
    const host = render(report(
      [{
        salesOrderId: "so-1", orderNumber: "SO-1001", customerId: "CUST-7", customerName: "Bếp Việt", shipTo: "12 Lê Lợi, Q1",
        shippedAt: "2026-12-02T03:00:00Z", lotId: "lot-1", lotCode: "L-2026-001", sku: "SAUCE-1KG", relation: "starting", quantity: 12, uom: "kg",
      }],
      { quantityShipped: 12, shippedOrderCount: 1, shippedCustomerCount: 1 },
    ));

    const shipped = host.querySelector(".shipped") as HTMLElement;
    expect(shipped.textContent).toContain("Bếp Việt");
    expect(shipped.textContent).toContain("CUST-7");
    expect(shipped.textContent).toContain("SO-1001");
    expect(shipped.textContent).toContain("12 Lê Lợi, Q1");
    expect(shipped.querySelectorAll(".shipment").length).toBe(1);
    expect(host.querySelector(".kpis")?.textContent?.replace(/\s+/g, " ")).toContain("12 / 30 kg");
  });

  it("shows the empty state for an older report without shipments", () => {
    const host = render(report(undefined));

    const shipped = host.querySelector(".shipped") as HTMLElement;
    expect(shipped.querySelectorAll(".shipment").length).toBe(0);
    expect(shipped.querySelector(".empty")).not.toBeNull();
    expect(host.querySelector(".kpis")?.textContent?.replace(/\s+/g, " ")).toContain("0 / 30 kg");
  });
});
