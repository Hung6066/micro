import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { CommerceApiService } from "./commerce-api.service";
import { environment } from "../../../environments/environment";

describe("CommerceApiService", () => {
  let api: CommerceApiService;
  let backend: HttpTestingController;
  const base = environment.commerceApiUrl;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    api = TestBed.inject(CommerceApiService);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  describe("checkout", () => {
    it("posts the purchase details to /orders with the caller's Idempotency-Key", () => {
      const details = { poNumber: "PO-1", deliveryAddress: "12 Nguyen Hue", note: "gate 2" };
      let placed: unknown;
      api.checkout("key-1", details).subscribe((order) => (placed = order));

      const request = backend.expectOne(`${base}/orders`);
      expect(request.request.method).toBe("POST");
      expect(request.request.headers.get("Idempotency-Key")).toBe("key-1");
      expect(request.request.body).toEqual(details);
      request.flush({ id: "o1" });
      expect(placed).toEqual({ id: "o1" });
    });

    it("sends an empty body when no details are given", () => {
      api.checkout("key-1").subscribe();
      const request = backend.expectOne(`${base}/orders`);
      expect(request.request.body).toEqual({});
      request.flush({ id: "o1" });
    });

    it("sends the same key again when the caller retries one checkout after a failure", () => {
      api.checkout("retry-key", { poNumber: "PO-7" }).subscribe({ error: () => undefined });
      backend.expectOne(`${base}/orders`).flush(null, { status: 503, statusText: "Service Unavailable" });

      api.checkout("retry-key", { poNumber: "PO-7" }).subscribe();
      const retry = backend.expectOne(`${base}/orders`);
      expect(retry.request.headers.get("Idempotency-Key")).toBe("retry-key");
      retry.flush({ id: "o1" });
    });
  });

  describe("createRfq", () => {
    it("posts to /rfqs with the Idempotency-Key header", () => {
      const body = { message: "Need 500 packs", lines: [{ productId: "p1", quantity: 500, notes: null }] };
      api.createRfq(body, "rfq-key").subscribe();
      const request = backend.expectOne(`${base}/rfqs`);
      expect(request.request.method).toBe("POST");
      expect(request.request.headers.get("Idempotency-Key")).toBe("rfq-key");
      expect(request.request.body).toEqual(body);
      request.flush({ id: "r1" });
    });
  });

  describe("orderFromQuote", () => {
    it("posts to /rfqs/{id}/order and URL-encodes the id", () => {
      api.orderFromQuote("r/1", { poNumber: "PO-2" }).subscribe();
      const request = backend.expectOne(`${base}/rfqs/r%2F1/order`);
      expect(request.request.method).toBe("POST");
      expect(request.request.body).toEqual({ poNumber: "PO-2" });
      expect(request.request.headers.has("Idempotency-Key")).toBeFalse();
      request.flush({ id: "o9" });
    });

    it("sends an empty body by default", () => {
      api.orderFromQuote("r1").subscribe();
      const request = backend.expectOne(`${base}/rfqs/r1/order`);
      expect(request.request.body).toEqual({});
      request.flush({ id: "o9" });
    });
  });

  describe("decideRfq", () => {
    for (const decision of ["accept", "reject"] as const) {
      it(`posts {decision: "${decision}"} to /rfqs/{id}/decision`, () => {
        api.decideRfq("r1", decision).subscribe();
        const request = backend.expectOne(`${base}/rfqs/r1/decision`);
        expect(request.request.method).toBe("POST");
        expect(request.request.body).toEqual({ decision });
        request.flush({ id: "r1", status: decision === "accept" ? "accepted" : "rejected" });
      });
    }
  });

  describe("catalog", () => {
    it("exposes the effective (tier) price as unitPrice", () => {
      let items: { unitPrice: number }[] = [];
      api.getProducts().subscribe((response) => (items = response.items));
      backend.expectOne(`${base}/products`).flush({ items: [{ id: "p1", effectiveUnitPrice: 72000, listUnitPrice: 85000 }] });
      expect(items[0].unitPrice).toBe(72000);
    });

    it("maps a single product the same way", () => {
      let unitPrice = 0;
      api.getProduct("p 1").subscribe((item) => (unitPrice = item.unitPrice));
      backend.expectOne(`${base}/products/p%201`).flush({ id: "p 1", effectiveUnitPrice: 50000 });
      expect(unitPrice).toBe(50000);
    });
  });

  it("decides a pending order approval with the decision and comment", () => {
    api.decideOrderApproval("o1", "reject", "over budget").subscribe();
    const request = backend.expectOne(`${base}/orders/o1/approval`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toEqual({ decision: "reject", comment: "over budget" });
    request.flush({ outcome: "rejected" });
  });
});
