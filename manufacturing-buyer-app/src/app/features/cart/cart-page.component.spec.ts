import { TestBed } from "@angular/core/testing";
import { Router } from "@angular/router";
import { of, throwError } from "rxjs";
import { HisHopeApiErrorMessageService, HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { AuthService } from "../../core/services/auth.service";
import { CartService } from "../../core/services/cart.service";
import { CommerceApiService, Order } from "../../core/services/commerce-api.service";
import { StorefrontService } from "../../core/services/storefront.service";
import { CartPageComponent } from "./cart-page.component";

describe("CartPageComponent checkout", () => {
  let api: jasmine.SpyObj<CommerceApiService>;
  let cart: jasmine.SpyObj<CartService>;
  let router: jasmine.SpyObj<Router>;
  let component: CartPageComponent;

  beforeEach(() => {
    api = jasmine.createSpyObj<CommerceApiService>("CommerceApiService", ["checkout"]);
    cart = jasmine.createSpyObj<CartService>("CartService", ["reset"]);
    router = jasmine.createSpyObj<Router>("Router", ["navigate"]);
    router.navigate.and.resolveTo(true);
    const errors = jasmine.createSpyObj<HisHopeApiErrorMessageService>("HisHopeApiErrorMessageService", ["message"]);
    errors.message.and.callFake((_error: unknown, fallbackKey?: string) => fallbackKey ?? "errors.unexpectedError");

    TestBed.configureTestingModule({
      providers: [
        { provide: CommerceApiService, useValue: api },
        { provide: CartService, useValue: cart },
        { provide: Router, useValue: router },
        { provide: HisHopeApiErrorMessageService, useValue: errors },
        { provide: HisHopeI18nService, useValue: {} },
        { provide: StorefrontService, useValue: {} },
        { provide: AuthService, useValue: {} },
      ],
    });
    component = TestBed.runInInjectionContext(() => new CartPageComponent());
  });

  function keys(): string[] {
    return api.checkout.calls.allArgs().map(([key]) => key);
  }

  /** Puts the component on the review step with the terms ticked, as a buyer would. */
  function readyToPlace(): void {
    component.quote.set({ goodsTotal: 100_000, vatAmount: 7_407, shippingFee: 30_000, total: 130_000, currency: "VND", province: "Đồng Tháp",
      freeShippingFrom: 1_000_000, remainingForFreeShipping: 900_000, paymentMethods: ["bank_transfer", "cod"], lines: [] });
    component.paymentMethod = "cod";
    component.province = "Đồng Tháp";
    component.addressLine = "Ấp Tây";
    component.ward = "xã Kim Sơn";
    component.step.set("review");
    component.acceptTerms = true;
  }

  it("retries a failed checkout with the same Idempotency-Key, then uses a new key for the next order", () => {
    api.checkout.and.returnValues(
      throwError(() => ({ status: 504 })),
      of({ id: "o1" } as Order),
      of({ id: "o2" } as Order),
    );
    readyToPlace();

    component.checkout();
    expect(component.error()).toBe("buyer.checkout.error");
    expect(component.busy()).toBeFalse();

    component.checkout();
    expect(cart.reset).toHaveBeenCalledTimes(1);
    expect(router.navigate).toHaveBeenCalledOnceWith(["/orders", "o1"]);

    component.busy.set(false);
    readyToPlace();
    component.checkout();

    const [first, retry, next] = keys();
    expect(first).toBeTruthy();
    expect(retry).toBe(first);
    expect(next).not.toBe(first);
  });

  it("ignores checkout while a request is in flight", () => {
    readyToPlace();
    component.busy.set(true);
    component.checkout();
    expect(api.checkout).not.toHaveBeenCalled();
  });

  it("does not place the order before the review step or without accepting the terms", () => {
    readyToPlace();
    component.acceptTerms = false;
    component.checkout();
    component.acceptTerms = true;
    component.step.set("details");
    component.checkout();
    expect(api.checkout).not.toHaveBeenCalled();
  });

  it("sends the chosen company shipping address, payment method and accepted terms version", () => {
    api.checkout.and.returnValue(of({ id: "o1" } as Order));
    readyToPlace();
    component.poNumber = " PO-9 ";
    component.note = " leave at gate ";
    component.shippingAddressId = "addr-1";
    component.province = "";
    component.checkout();
    expect(api.checkout.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      poNumber: "PO-9", note: "leave at gate", shippingAddressId: "addr-1", paymentMethod: "cod", acceptTerms: true, termsVersion: "2026-12-04",
    }));
    expect(api.checkout.calls.mostRecent().args[1]).not.toEqual(jasmine.objectContaining({ deliveryAddress: jasmine.anything() }));
  });

  it("sends the new two-level address with its province for a purchase without an address book", () => {
    api.checkout.and.returnValue(of({ id: "o1" } as Order));
    readyToPlace();
    component.addressLine = " 12 Nguyễn Huệ ";
    component.ward = " phường Sài Gòn ";
    component.province = "TP. Hồ Chí Minh";
    component.checkout();
    expect(api.checkout.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      deliveryAddress: "12 Nguyễn Huệ, phường Sài Gòn", province: "TP. Hồ Chí Minh",
    }));
  });

  it("only allows the review once the address, province, payment method and a shipping quote are set", () => {
    expect(component.canReview()).toBeFalse();
    readyToPlace();
    component.step.set("details");
    expect(component.canReview()).toBeTrue();
    component.paymentMethod = "";
    expect(component.canReview()).toBeFalse();
  });
});
