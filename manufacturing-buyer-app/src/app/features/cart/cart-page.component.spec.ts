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

  it("retries a failed checkout with the same Idempotency-Key, then uses a new key for the next order", () => {
    api.checkout.and.returnValues(
      throwError(() => ({ status: 504 })),
      of({ id: "o1" } as Order),
      of({ id: "o2" } as Order),
    );

    component.checkout();
    expect(component.error()).toBe("buyer.checkout.error");
    expect(component.busy()).toBeFalse();

    component.checkout();
    expect(cart.reset).toHaveBeenCalledTimes(1);
    expect(router.navigate).toHaveBeenCalledOnceWith(["/orders", "o1"]);

    component.busy.set(false);
    component.checkout();

    const [first, retry, next] = keys();
    expect(first).toBeTruthy();
    expect(retry).toBe(first);
    expect(next).not.toBe(first);
  });

  it("ignores checkout while a request is in flight", () => {
    component.busy.set(true);
    component.checkout();
    expect(api.checkout).not.toHaveBeenCalled();
  });

  it("sends the chosen company shipping address instead of a free-text address", () => {
    api.checkout.and.returnValue(of({ id: "o1" } as Order));
    component.poNumber = " PO-9 ";
    component.note = " leave at gate ";
    component.deliveryAddress = "ignored";
    component.shippingAddressId = "addr-1";
    component.checkout();
    expect(api.checkout.calls.mostRecent().args[1]).toEqual({ poNumber: "PO-9", note: "leave at gate", shippingAddressId: "addr-1" });
  });

  it("sends the trimmed delivery address for a purchase without an address book", () => {
    api.checkout.and.returnValue(of({ id: "o1" } as Order));
    component.deliveryAddress = " 12 Nguyen Hue ";
    component.checkout();
    expect(api.checkout.calls.mostRecent().args[1]).toEqual({ poNumber: "", deliveryAddress: "12 Nguyen Hue", note: "" });
  });
});
