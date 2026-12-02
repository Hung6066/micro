import { Injectable, computed, inject, signal } from "@angular/core";
import { Observable, catchError, map, of, switchMap, tap } from "rxjs";
import { CartLine, CommerceApiService } from "./commerce-api.service";
import { StorefrontService } from "./storefront.service";

const GUEST_CART_KEY = "nacoms.guest-cart.v1";

/**
 * Cart shared by the header badge and every page. Visitors keep their cart in this browser; once
 * signed in the cart lives in CommerceService and the guest lines are merged into it once.
 */
@Injectable({ providedIn: "root" })
export class CartService {
  private readonly api = inject(CommerceApiService);
  private readonly storefront = inject(StorefrontService);

  readonly lines = signal<CartLine[]>([]);
  readonly count = computed(() => this.lines().reduce((sum, line) => sum + line.quantity, 0));
  private signedIn = false;

  /** Loads the cart for the current visitor; merges a guest cart after sign-in. */
  load(): Observable<CartLine[]> {
    return this.storefront.signedIn().pipe(
      switchMap((signedIn) => {
        this.signedIn = signedIn;
        if (!signedIn) {
          this.lines.set(readGuestCart());
          return of(this.lines());
        }
        return this.api.getCart().pipe(
          switchMap((cart) => {
            const guest = readGuestCart();
            if (!guest.length) return of(cart.lines ?? []);
            const merged = mergeLines(cart.lines ?? [], guest);
            return this.api.updateCart(merged).pipe(
              tap(() => clearGuestCart()),
              map((saved) => saved.lines ?? merged),
            );
          }),
          catchError(() => of(this.lines())),
          tap((lines) => this.lines.set(lines)),
        );
      }),
    );
  }

  add(productId: string, quantity: number): Observable<CartLine[]> {
    return this.save(mergeLines(this.lines(), [{ productId, quantity }]));
  }

  setQuantity(productId: string, quantity: number): Observable<CartLine[]> {
    const lines = this.lines()
      .map((line) => (line.productId === productId ? { ...line, quantity } : line))
      .filter((line) => line.quantity > 0);
    return this.save(lines);
  }

  remove(productId: string): Observable<CartLine[]> {
    return this.setQuantity(productId, 0);
  }

  /** After checkout the server cart is empty. */
  reset(): void {
    this.lines.set([]);
  }

  private save(lines: CartLine[]): Observable<CartLine[]> {
    if (!this.signedIn) {
      writeGuestCart(lines);
      this.lines.set(lines);
      return of(lines);
    }
    return this.api.updateCart(lines).pipe(
      map((saved) => saved.lines ?? lines),
      tap((saved) => this.lines.set(saved)),
    );
  }
}

function mergeLines(base: readonly CartLine[], extra: readonly CartLine[]): CartLine[] {
  const merged = new Map(base.map((line) => [line.productId, line.quantity]));
  for (const line of extra) {
    merged.set(line.productId, (merged.get(line.productId) ?? 0) + line.quantity);
  }
  return [...merged].map(([productId, quantity]) => ({ productId, quantity }));
}

function readGuestCart(): CartLine[] {
  try {
    const parsed = JSON.parse(localStorage.getItem(GUEST_CART_KEY) ?? "[]");
    return Array.isArray(parsed)
      ? parsed.filter(
          (line): line is CartLine =>
            typeof line?.productId === "string" && Number.isInteger(line?.quantity) && line.quantity > 0,
        )
      : [];
  } catch {
    return [];
  }
}

function writeGuestCart(lines: readonly CartLine[]): void {
  try {
    localStorage.setItem(GUEST_CART_KEY, JSON.stringify(lines));
  } catch {
    // Storage blocked (private mode): the cart still works for this page view.
  }
}

function clearGuestCart(): void {
  try {
    localStorage.removeItem(GUEST_CART_KEY);
  } catch {
    // ignore
  }
}
