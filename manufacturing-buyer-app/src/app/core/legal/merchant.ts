/**
 * Merchant facts shown on the storefront (footer, contact page, policies) as required for an
 * e-commerce website notified to the Ministry of Industry and Trade (Nghị định 52/2013/NĐ-CP,
 * sửa đổi bởi Nghị định 85/2021/NĐ-CP). This is the single source: templates and policy texts
 * read these values, never a copy.
 *
 * An empty string means "not known yet": the UI hides that line until Nacoms confirms the value.
 */
export interface MerchantBankAccount {
  bankName: string;
  branch: string;
  accountNumber: string;
  accountName: string;
}

export interface MerchantInfo {
  /** Tên pháp lý theo giấy chứng nhận đăng ký doanh nghiệp. */
  legalName: string;
  internationalName: string;
  shortName: string;
  brandName: string;
  /** Mã số doanh nghiệp, cũng là mã số thuế. */
  enterpriseCode: string;
  /** Ngày bắt đầu hoạt động / cấp đăng ký lần đầu, ISO yyyy-mm-dd. */
  registeredOn: string;
  /** Cơ quan cấp giấy chứng nhận đăng ký doanh nghiệp. Not known: rendered only when set. */
  registrationIssuer: string;
  address: string;
  legalRepresentative: string;
  hotline: string;
  email: string;
  /** Đầu mối tiếp nhận khiếu nại; the department name is a translation key. */
  complaints: { departmentKey: string; email: string; hotline: string };
  /** Tài khoản nhận chuyển khoản. Not known: policies say Nacoms sends it with the order confirmation. */
  bankAccount: MerchantBankAccount;
  /**
   * Link of the "Đã thông báo Bộ Công Thương" badge (online.gov.vn), issued after the
   * notification is accepted. Rendered only when set.
   */
  moitNotificationUrl: string;
}

export const MERCHANT: MerchantInfo = {
  legalName: "CÔNG TY TNHH NACOMS",
  internationalName: "NACOMS LIMITED COMPANY",
  shortName: "NACOMS CO.,LTD",
  brandName: "Nacoms",
  enterpriseCode: "1201671874",
  registeredOn: "2023-03-14",
  registrationIssuer: "",
  address: "Ấp Tây, Xã Kim Sơn, Tỉnh Đồng Tháp, Việt Nam",
  legalRepresentative: "Châu Thị Lan Phương",
  hotline: "0912 450 440",
  email: "nacomsvn@gmail.com",
  complaints: {
    departmentKey: "buyer.legal.merchant.complaintsDepartment",
    email: "nacomsvn@gmail.com",
    hotline: "0912 450 440",
  },
  bankAccount: { bankName: "", branch: "", accountNumber: "", accountName: "" },
  moitNotificationUrl: "",
};

/**
 * Version of the terms and policies currently published. Checkout records it with the order so
 * Nacoms can show which text the buyer accepted. Change it (and LEGAL_EFFECTIVE_DATE) whenever
 * a policy text changes in substance.
 */
export const LEGAL_TERMS_VERSION = "2026-12-04";

/** Ngày hiệu lực of the current policy texts, ISO yyyy-mm-dd. */
export const LEGAL_EFFECTIVE_DATE = "2026-12-04";

export type LegalPageId =
  | "terms"
  | "ordering"
  | "payment"
  | "shipping"
  | "returns"
  | "defects"
  | "complaints"
  | "privacy";

export interface LegalPageLink {
  id: LegalPageId;
  path: string;
  labelKey: string;
}

/** Every policy page, in footer order. Paths are the public (Vietnamese) URLs. */
export const LEGAL_PAGES: readonly LegalPageLink[] = [
  { id: "terms", path: "/dieu-khoan-su-dung", labelKey: "buyer.legal.page.terms" },
  { id: "ordering", path: "/chinh-sach/dat-hang", labelKey: "buyer.legal.page.ordering" },
  { id: "payment", path: "/chinh-sach/thanh-toan", labelKey: "buyer.legal.page.payment" },
  { id: "shipping", path: "/chinh-sach/van-chuyen", labelKey: "buyer.legal.page.shipping" },
  { id: "returns", path: "/chinh-sach/doi-tra-hoan-tien", labelKey: "buyer.legal.page.returns" },
  { id: "defects", path: "/chinh-sach/xu-ly-hang-loi", labelKey: "buyer.legal.page.defects" },
  { id: "complaints", path: "/chinh-sach/khieu-nai", labelKey: "buyer.legal.page.complaints" },
  { id: "privacy", path: "/chinh-sach/bao-mat", labelKey: "buyer.legal.page.privacy" },
];

export const CONTACT_PAGE_PATH = "/lien-he";
export const NEWSLETTER_UNSUBSCRIBE_PATH = "/huy-nhan-tin";

export function legalPagePath(id: LegalPageId): string {
  return LEGAL_PAGES.find((page) => page.id === id)!.path;
}

/** dd/mm/yyyy, the form Vietnamese legal texts use (and readable in English too). */
export function formatLegalDate(isoDate: string): string {
  const [year, month, day] = isoDate.split("-");
  return `${day}/${month}/${year}`;
}

/** `tel:` link for a display number such as "0912 450 440". */
export function telHref(phone: string): string {
  return `tel:${phone.replace(/[^\d+]/g, "")}`;
}

export function hasBankAccount(account: MerchantBankAccount = MERCHANT.bankAccount): boolean {
  return Boolean(account.bankName && account.accountNumber && account.accountName);
}
