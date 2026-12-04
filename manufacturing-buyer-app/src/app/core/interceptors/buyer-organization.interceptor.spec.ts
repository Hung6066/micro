import { TestBed } from "@angular/core/testing";
import { HttpClient, provideHttpClient, withInterceptors } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { buyerOrganizationInterceptor } from "./buyer-organization.interceptor";
import { BuyerCompanyChoice, BuyerOrganizationService, PERSONAL } from "../services/buyer-organization.service";
import { environment } from "../../../environments/environment";

const STORAGE_KEY = "nacoms.buyer-organization.v1";
const HEADER = "X-Buyer-Organization";

describe("buyerOrganizationInterceptor", () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let organizations: BuyerOrganizationService;
  let storedBefore: string | null;
  const commerce = environment.commerceApiUrl;
  const company: BuyerCompanyChoice = { id: "org-1", legalName: "Cong ty A", code: "A", status: "active", role: "buyer" };

  beforeEach(() => {
    storedBefore = localStorage.getItem(STORAGE_KEY);
    localStorage.removeItem(STORAGE_KEY);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([buyerOrganizationInterceptor])), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
    organizations = TestBed.inject(BuyerOrganizationService);
  });

  afterEach(() => {
    backend.verify();
    if (storedBefore === null) localStorage.removeItem(STORAGE_KEY);
    else localStorage.setItem(STORAGE_KEY, storedBefore);
  });

  function headerFor(url: string): string | null {
    http.get(url).subscribe();
    const request = backend.expectOne(url);
    request.flush({});
    return request.request.headers.get(HEADER);
  }

  it("adds the selected company to commerce API calls", () => {
    organizations.companies.set([company]);
    organizations.selected.set("org-1");
    expect(headerFor(`${commerce}/orders`)).toBe("org-1");
    expect(headerFor(`${commerce}/cart`)).toBe("org-1");
  });

  it('sends "personal" when the person buys for themselves', () => {
    organizations.companies.set([company]);
    organizations.selected.set(PERSONAL);
    expect(headerFor(`${commerce}/orders`)).toBe("personal");
  });

  it("adds nothing when no company is selected", () => {
    organizations.companies.set([company]);
    organizations.selected.set(null);
    expect(headerFor(`${commerce}/orders`)).toBeNull();
  });

  it("adds nothing for a person without companies and no stored choice", () => {
    expect(headerFor(`${commerce}/orders`)).toBeNull();
  });

  it("uses the stored choice until the company list has loaded", () => {
    localStorage.setItem(STORAGE_KEY, "org-stored");
    expect(headerFor(`${commerce}/orders`)).toBe("org-stored");
  });

  it("leaves non-commerce APIs alone", () => {
    organizations.companies.set([company]);
    organizations.selected.set("org-1");
    expect(headerFor(`${environment.manufacturingApiUrl}/products/FX-MIX/availability`)).toBeNull();
    expect(headerFor(`${environment.contentApiUrl}/pages/home`)).toBeNull();
    expect(headerFor("/assets/i18n/vi.json")).toBeNull();
  });

  it("leaves the company list and the anonymous storefront alone", () => {
    organizations.companies.set([company]);
    organizations.selected.set("org-1");
    expect(headerFor(`${commerce}/me/organizations`)).toBeNull();
    expect(headerFor(`${commerce}/public/products`)).toBeNull();
  });
});
