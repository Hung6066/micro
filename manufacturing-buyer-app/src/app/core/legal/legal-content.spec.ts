import { legalDocument, legalLocale } from "./legal-content";
import { LEGAL_PAGES, LEGAL_TERMS_VERSION, MERCHANT, formatLegalDate, telHref } from "./merchant";

describe("legal content", () => {
  it("has a Vietnamese and an English text with sections for every policy page", () => {
    for (const page of LEGAL_PAGES) {
      for (const locale of ["vi", "en"] as const) {
        const doc = legalDocument(page.id, locale);
        expect(doc.title).withContext(`${page.id}/${locale}`).toBeTruthy();
        expect(doc.sections.length).withContext(`${page.id}/${locale}`).toBeGreaterThan(1);
      }
    }
  });

  it("uses Vietnamese slugs, all distinct", () => {
    const paths = LEGAL_PAGES.map((page) => page.path);
    expect(new Set(paths).size).toBe(paths.length);
    expect(paths).toContain("/chinh-sach/bao-mat");
    expect(paths).toContain("/dieu-khoan-su-dung");
  });

  it("says Nacoms sends the bank details with the confirmation while no account is configured", () => {
    const text = JSON.stringify(legalDocument("payment", "vi"));
    expect(MERCHANT.bankAccount.accountNumber).toBe("");
    expect(text).toContain("Nacoms gửi thông tin tài khoản nhận chuyển khoản cho bạn khi xác nhận đơn hàng");
  });

  it("shows a configured bank account", () => {
    const original = { ...MERCHANT.bankAccount };
    try {
      Object.assign(MERCHANT.bankAccount, { bankName: "Ngân hàng A", accountNumber: "123", accountName: "CONG TY TNHH NACOMS" });
      expect(JSON.stringify(legalDocument("payment", "vi"))).toContain("số tài khoản 123, ngân hàng Ngân hàng A");
    } finally {
      Object.assign(MERCHANT.bankAccount, original);
    }
  });

  it("does not state shipping amounts (they are configured server-side)", () => {
    const text = JSON.stringify(legalDocument("shipping", "vi")) + JSON.stringify(legalDocument("shipping", "en"));
    expect(text).not.toMatch(/\d[\d.,]*\s*(đ|₫|VND|dong)/i);
  });

  it("maps i18n locales to the text language", () => {
    expect(legalLocale("vi-VN")).toBe("vi");
    expect(legalLocale("en")).toBe("en");
    expect(legalLocale("en-US")).toBe("en");
    expect(legalLocale(undefined)).toBe("vi");
  });

  it("formats dates, phone links and exposes the terms version", () => {
    expect(formatLegalDate("2023-03-14")).toBe("14/03/2023");
    expect(telHref("0912 450 440")).toBe("tel:0912450440");
    expect(LEGAL_TERMS_VERSION).toBe("2026-12-04");
  });
});
