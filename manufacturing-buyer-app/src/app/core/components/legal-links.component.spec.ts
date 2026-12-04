import { DOCUMENT } from "@angular/common";
import { PLATFORM_ID } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { provideRouter } from "@angular/router";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { buyerLegalTranslations } from "../i18n/buyer-legal-translations";
import { LegalLinksComponent } from "./legal-links.component";

function legalI18n(document: Document, platformId: object): HisHopeI18nService {
  const i18n = new HisHopeI18nService(document, platformId);
  for (const [locale, translations] of Object.entries(buyerLegalTranslations)) {
    i18n.registerTranslations(locale, translations);
  }
  i18n.setLocale("vi-VN", false);
  return i18n;
}

describe("LegalLinksComponent", () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [LegalLinksComponent],
      providers: [
        provideRouter([]),
        { provide: HisHopeI18nService, useFactory: legalI18n, deps: [DOCUMENT, PLATFORM_ID] },
      ],
    });
  });

  it("links the terms, returns, shipping, payment and privacy pages in a new tab", () => {
    const fixture = TestBed.createComponent(LegalLinksComponent);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const links = Array.from(element.querySelectorAll("a"));

    expect(links.map((a) => a.getAttribute("href"))).toEqual([
      "/dieu-khoan-su-dung",
      "/chinh-sach/doi-tra-hoan-tien",
      "/chinh-sach/van-chuyen",
      "/chinh-sach/thanh-toan",
      "/chinh-sach/bao-mat",
    ]);
    expect(links.every((a) => a.getAttribute("target") === "_blank")).toBeTrue();
    expect(element.textContent?.replace(/\s+/g, " ").trim()).toBe(
      "Bằng việc đặt hàng, bạn đồng ý với Điều khoản sử dụng, Chính sách đổi trả, Vận chuyển, Thanh toán và Bảo mật.",
    );
  });

  it("can open the policies in the same tab", () => {
    const fixture = TestBed.createComponent(LegalLinksComponent);
    fixture.componentRef.setInput("newTab", false);
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector("a")?.getAttribute("target")).toBeNull();
  });
});
