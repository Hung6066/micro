import { Injectable, inject, signal } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import { catchError, of } from "rxjs";
import { environment } from "../../../environments/environment";

export interface BuyerCompanyChoice {
  id: string;
  legalName: string;
  code: string;
  status: string;
  role: string;
}

const STORAGE_KEY = "nacoms.buyer-organization.v1";
export const PERSONAL = "personal";

/**
 * Which buyer company the signed-in person is acting for (header X-Buyer-Organization), or "personal"
 * for a retail purchase. Only shown when the person belongs to at least one company.
 */
@Injectable({ providedIn: "root" })
export class BuyerOrganizationService {
  private readonly http = inject(HttpClient);
  readonly companies = signal<BuyerCompanyChoice[]>([]);
  readonly selected = signal<string | null>(readStored());

  /** The current company lets this person approve orders (admin or approver). */
  canApprove(): boolean {
    const current = this.companies().find((c) => c.id === this.selected());
    return !!current && (current.role === "admin" || current.role === "approver");
  }

  load(): void {
    this.http
      .get<{ enabled: boolean; items: BuyerCompanyChoice[] }>(`${environment.commerceApiUrl}/me/organizations`)
      .pipe(catchError(() => of({ enabled: false, items: [] as BuyerCompanyChoice[] })))
      .subscribe((result) => {
        const items = result.enabled ? result.items : [];
        this.companies.set(items);
        const current = this.selected();
        // Default: the only company; with several, the first one (the server asks for a choice otherwise).
        if (!items.length) this.store(null);
        else if (!current || (current !== PERSONAL && !items.some((c) => c.id === current))) this.store(items[0].id);
      });
  }

  /** Switches company; pages reload so prices, cart and orders follow the new company. */
  choose(value: string): void {
    if (value === this.selected()) return;
    this.store(value);
    window.location.reload();
  }

  /** Header value for commerce calls, or null when the person has no company. */
  headerValue(): string | null {
    return this.companies().length ? this.selected() : readStored();
  }

  private store(value: string | null): void {
    this.selected.set(value);
    try {
      if (value) localStorage.setItem(STORAGE_KEY, value);
      else localStorage.removeItem(STORAGE_KEY);
    } catch {
      /* storage unavailable: the choice lasts for this page only */
    }
  }
}

function readStored(): string | null {
  try {
    return localStorage.getItem(STORAGE_KEY);
  } catch {
    return null;
  }
}
