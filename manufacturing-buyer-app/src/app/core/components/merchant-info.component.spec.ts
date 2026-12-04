import { DOCUMENT } from "@angular/common";
import { PLATFORM_ID } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { buyerLegalTranslations } from "../i18n/buyer-legal-translations";
import { MERCHANT } from "../legal/merchant";
import { MerchantInfoComponent } from "./merchant-info.component";

function legalI18n(document: Document, platformId: object): HisHopeI18nService {
  const i18n = new HisHopeI18nService(document, platformId);
  for (const [locale, translations] of Object.entries(buyerLegalTranslations)) {
    i18n.registerTranslations(locale, translations);
  }
  i18n.setLocale("vi-VN", false);
  return i18n;
}

describe("MerchantInfoComponent", () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [MerchantInfoComponent],
      providers: [{ provide: HisHopeI18nService, useFactory: legalI18n, deps: [DOCUMENT, PLATFORM_ID] }],
    });
  });

  function render(layout: "footer" | "page" = "footer"): HTMLElement {
    const fixture = TestBed.createComponent(MerchantInfoComponent);
    fixture.componentRef.setInput("layout", layout);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it("renders the identity a notified e-commerce website must show", () => {
    const text = render().textContent ?? "";

    expect(text).toContain("CÔNG TY TNHH NACOMS");
    expect(text).toContain("Ấp Tây, Xã Kim Sơn, Tỉnh Đồng Tháp, Việt Nam");
    expect(text).toContain("Mã số doanh nghiệp/Mã số thuế");
    expect(text).toContain("1201671874");
    expect(text).toContain("hoạt động từ 14/03/2023");
    expect(text).toContain("nacomsvn@gmail.com");
    expect(text).toContain("0912 450 440");
    expect(text).toContain("Bộ phận Chăm sóc khách hàng");
  });

  it("links the hotline and e-mail", () => {
    const element = render();
    const hrefs = Array.from(element.querySelectorAll("a")).map((a) => a.getAttribute("href"));

    expect(hrefs).toContain("tel:0912450440");
    expect(hrefs).toContain("mailto:nacomsvn@gmail.com");
  });

  it("shows the legal representative and international name only on the full (page) layout", () => {
    expect(render("footer").textContent).not.toContain("Châu Thị Lan Phương");

    const page = render("page").textContent ?? "";
    expect(page).toContain("Châu Thị Lan Phương");
    expect(page).toContain("NACOMS LIMITED COMPANY");
  });

  describe("registration issuer", () => {
    const original = MERCHANT.registrationIssuer;
    afterEach(() => (MERCHANT.registrationIssuer = original));

    it("is hidden while unknown", () => {
      MERCHANT.registrationIssuer = "";
      expect(render().querySelector("[data-testid=merchant-issuer]")).toBeNull();
    });

    it("is shown once configured", () => {
      MERCHANT.registrationIssuer = "Sở Tài chính Tỉnh Đồng Tháp";
      const issuer = render().querySelector("[data-testid=merchant-issuer]");
      expect(issuer?.textContent).toContain("Nơi cấp: Sở Tài chính Tỉnh Đồng Tháp");
    });
  });
});
