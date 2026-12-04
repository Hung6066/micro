import { Routes } from "@angular/router";
import { authGuard } from "./core/guards/auth.guard";
import { endUserPortalGuard } from "./core/guards/end-user-portal.guard";
import { LEGAL_PAGES } from "./core/legal/merchant";

// Storefront pages (home, catalog, product, cart, blog, cooperation) are public; checkout,
// orders, RFQ and account pages require a signed-in end-user buyer.
export const routes: Routes = [
  { path: "", pathMatch: "full", redirectTo: "home" },
  {
    path: "home",
    loadComponent: () =>
      import("./features/home/home-page.component").then((m) => m.HomePageComponent),
  },
  {
    path: "auth/login",
    loadComponent: () =>
      import("./features/auth/login.component").then((m) => m.LoginComponent),
  },
  {
    path: "auth/callback",
    loadComponent: () =>
      import("./features/auth/callback.component").then((m) => m.CallbackComponent),
  },
  {
    path: "catalog",
    loadComponent: () =>
      import("./features/catalog/catalog-page.component").then((m) => m.CatalogPageComponent),
  },
  {
    path: "catalog/:productId",
    loadComponent: () =>
      import("./features/catalog/product-detail-page.component").then(
        (m) => m.ProductDetailPageComponent,
      ),
  },
  {
    path: "cart",
    loadComponent: () =>
      import("./features/cart/cart-page.component").then((m) => m.CartPageComponent),
  },
  {
    path: "orders",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/orders/orders-page.component").then((m) => m.OrdersPageComponent),
  },
  {
    path: "account/activate",
    loadComponent: () =>
      import("./features/account/activate-page.component").then((m) => m.ActivatePageComponent),
  },
  {
    path: "account/security",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/account/security-page.component").then((m) => m.SecurityPageComponent),
  },
  {
    path: "company",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/company/company-page.component").then((m) => m.CompanyPageComponent),
  },
  {
    path: "approvals",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/approvals/approvals-page.component").then((m) => m.ApprovalsPageComponent),
  },
  {
    path: "orders/:orderId",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/orders/order-detail-page.component").then(
        (m) => m.OrderDetailPageComponent,
      ),
  },
  {
    path: "profile",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/profile/profile-page.component").then((m) => m.ProfilePageComponent),
  },
  {
    path: "khieu-nai-cua-toi",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () => import("./features/complaints/complaints-page.component").then((m) => m.ComplaintsPageComponent),
  },
  {
    path: "notifications",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/notifications/notifications-page.component").then(
        (m) => m.NotificationsPageComponent,
      ),
  },
  {
    path: "blog",
    loadComponent: () =>
      import("./features/blog/blog-list-page.component").then((m) => m.BlogListPageComponent),
  },
  {
    path: "blog/:slug",
    loadComponent: () =>
      import("./features/blog/blog-detail-page.component").then((m) => m.BlogDetailPageComponent),
  },
  {
    path: "cooperation",
    loadComponent: () =>
      import("./features/cooperation/cooperation-page.component").then(
        (m) => m.CooperationPageComponent,
      ),
  },
  {
    path: "rfq",
    canActivate: [authGuard, endUserPortalGuard],
    loadComponent: () =>
      import("./features/rfq/rfq-page.component").then((m) => m.RfqPageComponent),
  },
  // Merchant information and policies required for a website notified to the Ministry of
  // Industry and Trade (Bộ Công Thương). Policy paths come from LEGAL_PAGES (core/legal/merchant.ts).
  {
    path: "lien-he",
    loadComponent: () =>
      import("./features/legal/contact-page.component").then((m) => m.ContactPageComponent),
  },
  ...LEGAL_PAGES.map((page) => ({
    path: page.path.slice(1),
    data: { policy: page.id },
    loadComponent: () =>
      import("./features/legal/policy-page.component").then((m) => m.PolicyPageComponent),
  })),
  {
    path: "huy-nhan-tin",
    loadComponent: () =>
      import("./features/legal/newsletter-unsubscribe-page.component").then(
        (m) => m.NewsletterUnsubscribePageComponent,
      ),
  },
  { path: "**", redirectTo: "home" },
];
