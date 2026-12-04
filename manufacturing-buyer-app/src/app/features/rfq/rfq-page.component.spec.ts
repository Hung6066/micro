import { TestBed } from "@angular/core/testing";
import { Router } from "@angular/router";
import { Subject, of, throwError } from "rxjs";
import { HisHopeApiErrorMessageService, HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, Order, Rfq } from "../../core/services/commerce-api.service";
import { RfqPageComponent } from "./rfq-page.component";

function rfq(overrides: Partial<Rfq> = {}): Rfq {
  return {
    id: "r1",
    tenantKey: "nacoms",
    buyerUserId: "u1",
    status: "accepted",
    message: "Need packs",
    createdAt: "2026-12-01T00:00:00Z",
    lines: [
      { productId: "p1", quantity: 100, quotedUnitPrice: 70000 },
      { productId: "p2", quantity: 50, quotedUnitPrice: 0 },
    ],
    ...overrides,
  };
}

describe("RfqPageComponent", () => {
  let api: jasmine.SpyObj<CommerceApiService>;
  let router: jasmine.SpyObj<Router>;
  let errors: jasmine.SpyObj<HisHopeApiErrorMessageService>;
  let component: RfqPageComponent;

  beforeEach(() => {
    api = jasmine.createSpyObj<CommerceApiService>("CommerceApiService", [
      "getProducts",
      "getRfqs",
      "createRfq",
      "orderFromQuote",
      "decideRfq",
    ]);
    api.getRfqs.and.returnValue(of({ items: [] }));
    router = jasmine.createSpyObj<Router>("Router", ["navigate"]);
    router.navigate.and.resolveTo(true);
    errors = jasmine.createSpyObj<HisHopeApiErrorMessageService>("HisHopeApiErrorMessageService", ["message"]);
    errors.message.and.callFake((_error: unknown, fallbackKey?: string) => fallbackKey ?? "errors.unexpectedError");

    TestBed.configureTestingModule({
      providers: [
        { provide: CommerceApiService, useValue: api },
        { provide: Router, useValue: router },
        { provide: HisHopeApiErrorMessageService, useValue: errors },
        { provide: HisHopeI18nService, useValue: {} },
      ],
    });
    // The class logic is under test, not the template: construct it in an injection context.
    component = TestBed.runInInjectionContext(() => new RfqPageComponent());
  });

  describe("hasLinePrices", () => {
    it("is true when every line has a quoted unit price (0 counts as a price)", () => {
      expect(component.hasLinePrices(rfq())).toBeTrue();
    });

    it("is false when any line has no price", () => {
      expect(component.hasLinePrices(rfq({ lines: [{ productId: "p1", quantity: 1, quotedUnitPrice: 5 }, { productId: "p2", quantity: 1, quotedUnitPrice: null }] }))).toBeFalse();
      expect(component.hasLinePrices(rfq({ lines: [{ productId: "p1", quantity: 1 }] }))).toBeFalse();
    });

    it("is false for a quote without lines (total-only quote)", () => {
      expect(component.hasLinePrices(rfq({ lines: [] }))).toBeFalse();
    });
  });

  describe("isExpired", () => {
    beforeEach(() => {
      jasmine.clock().install();
      jasmine.clock().mockDate(new Date("2026-12-04T12:00:00Z"));
    });
    afterEach(() => jasmine.clock().uninstall());

    it("is false without a validUntil", () => {
      expect(component.isExpired(rfq({ validUntil: null }))).toBeFalse();
      expect(component.isExpired(rfq({ validUntil: undefined }))).toBeFalse();
    });

    it("is false while the quote is still valid", () => {
      expect(component.isExpired(rfq({ validUntil: "2026-12-04T12:00:01Z" }))).toBeFalse();
    });

    it("is true at and after validUntil", () => {
      expect(component.isExpired(rfq({ validUntil: "2026-12-04T12:00:00Z" }))).toBeTrue();
      expect(component.isExpired(rfq({ validUntil: "2026-12-01T00:00:00Z" }))).toBeTrue();
    });
  });

  describe("orderFromQuote", () => {
    it("places the order and navigates to /orders/<id>", () => {
      api.orderFromQuote.and.returnValue(of({ id: "o42" } as Order));
      component.orderFromQuote(rfq({ id: "r7" }));
      expect(api.orderFromQuote).toHaveBeenCalledOnceWith("r7");
      expect(router.navigate).toHaveBeenCalledOnceWith(["/orders", "o42"]);
      expect(component.ordering()).toBeNull();
      expect(component.statusKey()).toBe("");
    });

    it("shows the order error key and stays on the page when the API fails", () => {
      const failure = { status: 409 };
      api.orderFromQuote.and.returnValue(throwError(() => failure));
      component.orderFromQuote(rfq());
      expect(errors.message).toHaveBeenCalledWith(failure, "buyer.rfq.orderError");
      expect(component.statusKey()).toBe("buyer.rfq.orderError");
      expect(router.navigate).not.toHaveBeenCalled();
      expect(component.ordering()).toBeNull();
    });

    it("ignores a second click while the first order is in flight", () => {
      const pending = new Subject<Order>();
      api.orderFromQuote.and.returnValue(pending);
      component.orderFromQuote(rfq({ id: "r1" }));
      expect(component.ordering()).toBe("r1");
      component.orderFromQuote(rfq({ id: "r1" }));
      component.orderFromQuote(rfq({ id: "r2" }));
      expect(api.orderFromQuote).toHaveBeenCalledTimes(1);
      pending.next({ id: "o1" } as Order);
      pending.complete();
      expect(router.navigate).toHaveBeenCalledOnceWith(["/orders", "o1"]);
    });
  });

  describe("decide", () => {
    it("replaces the answered RFQ and shows the accepted notice", () => {
      component.rfqs.set([rfq({ id: "r1", status: "quoted" }), rfq({ id: "r2", status: "quoted" })]);
      api.decideRfq.and.returnValue(of(rfq({ id: "r1", status: "accepted" })));
      component.decide(rfq({ id: "r1" }), "accept");
      expect(api.decideRfq).toHaveBeenCalledOnceWith("r1", "accept");
      expect(component.rfqs().map((item) => item.status)).toEqual(["accepted", "quoted"]);
      expect(component.statusKey()).toBe("buyer.rfq.acceptedNotice");
      expect(component.deciding()).toBeNull();
    });

    it("shows the decision error key on failure", () => {
      api.decideRfq.and.returnValue(throwError(() => ({ status: 422 })));
      component.decide(rfq(), "reject");
      expect(component.statusKey()).toBe("buyer.rfq.decisionError");
      expect(component.deciding()).toBeNull();
    });
  });

  describe("submit", () => {
    beforeEach(() => {
      component.message = "Need 100 packs";
      component.lines = [{ productId: "p1", quantity: 100, notes: "" }];
    });

    it("refuses an invalid draft without calling the API", () => {
      component.message = "   ";
      component.submit();
      expect(component.statusKey()).toBe("buyer.rfq.errorInvalid");
      expect(api.createRfq).not.toHaveBeenCalled();
    });

    it("reuses the idempotency key when retrying a failed RFQ and takes a new one after success", () => {
      api.createRfq.and.returnValues(throwError(() => ({ status: 0 })), of(rfq()), of(rfq()));
      component.submit();
      expect(component.statusKey()).toBe("buyer.rfq.errorSubmit");
      component.submit();
      expect(component.statusKey()).toBe("buyer.rfq.success");
      component.message = "Another request";
      component.submit();

      const keys = api.createRfq.calls.allArgs().map(([, key]) => key);
      expect(keys.length).toBe(3);
      expect(keys[0]).toBeTruthy();
      expect(keys[1]).toBe(keys[0]);
      expect(keys[2]).not.toBe(keys[0]);
      expect(api.createRfq.calls.argsFor(0)[0]).toEqual({
        message: "Need 100 packs",
        lines: [{ productId: "p1", quantity: 100, notes: null }],
      });
    });
  });
});
