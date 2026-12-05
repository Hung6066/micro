import { Routes } from "@angular/router";
import { authGuard } from "./core/guards/auth.guard";
import { operatorPortalGuard } from "./core/guards/operator-portal.guard";
import { CommercePermission, requirePermission } from "./core/guards/permission.guard";

export const routes: Routes = [
  { path: "", pathMatch: "full", redirectTo: "dashboard" },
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
    path: "dashboard",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/dashboard/dashboard-page.component").then(
        (m) => m.DashboardPageComponent,
      ),
  },
  {
    path: "inventory/lots",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/inventory/lots-page.component").then(
        (m) => m.LotsPageComponent,
      ),
  },
  {
    path: "production",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/production/production-page.component").then(
        (m) => m.ProductionPageComponent,
      ),
  },
  {
    path: "procurement",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/procurement/procurement-page.component").then(
        (m) => m.ProcurementPageComponent,
      ),
  },
  {
    path: "master-data",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () => import("./features/master-data/master-data-page.component").then((m) => m.MasterDataPageComponent),
  },
  {
    path: "audit",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () => import("./features/audit/audit-page.component").then((m) => m.AuditPageComponent),
  },
  {
    path: "recall",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () => import("./features/recall/recall-page.component").then((m) => m.RecallPageComponent),
  },
  {
    path: "traceability",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () => import("./features/traceability/traceability-page.component").then((m) => m.TraceabilityPageComponent),
  },
  {
    path: "recipes",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/recipes/recipes-page.component").then(
        (m) => m.RecipesPageComponent,
      ),
  },
  {
    path: "product-specifications",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/product-specifications/product-specifications-page.component").then(
        (m) => m.ProductSpecificationsPageComponent,
      ),
  },
  {
    path: "quality-inspections",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/quality-inspections/quality-inspections-page.component").then(
        (m) => m.QualityInspectionsPageComponent,
      ),
  },
  {
    path: "deviations",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/deviations/deviations-page.component").then(
        (m) => m.DeviationsPageComponent,
      ),
  },
  {
    path: "capas",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () => import("./features/capas/capas-page.component").then((m) => m.CapasPageComponent),
  },
  {
    path: "forecast",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/forecast/forecast-page.component").then(
        (m) => m.ForecastPageComponent,
      ),
  },
  {
    path: "sales-allocation",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/sales-allocation/sales-allocation-page.component").then(
        (m) => m.SalesAllocationPageComponent,
      ),
  },
  {
    path: "maintenance",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/maintenance/maintenance-page.component").then(
        (m) => m.MaintenancePageComponent,
      ),
  },
  {
    path: "users",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/users/users-page.component").then((m) => m.UsersPageComponent),
  },
  {
    path: "products",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersUpdate)],
    loadComponent: () => import("./features/products/products-page.component").then((m) => m.ProductsPageComponent),
  },
  {
    path: "orders",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersView, CommercePermission.ordersUpdate)],
    loadComponent: () =>
      import("./features/orders/orders-page.component").then((m) => m.OrdersPageComponent),
  },
  {
    path: "content",
    canActivate: [authGuard, operatorPortalGuard],
    loadComponent: () =>
      import("./features/content/content-page.component").then((m) => m.ContentPageComponent),
  },
  {
    path: "organizations",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersView, CommercePermission.ordersUpdate)],
    loadComponent: () =>
      import("./features/organizations/organizations-page.component").then((m) => m.OrganizationsPageComponent),
  },
  {
    path: "complaints",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersView)],
    loadComponent: () =>
      import("./features/complaints/complaints-page.component").then((m) => m.ComplaintsPageComponent),
  },
  {
    path: "misa",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersView)],
    loadComponent: () => import("./features/misa/misa-sync-page.component").then((m) => m.MisaSyncPageComponent),
  },
  {
    path: "customers",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.ordersView)],
    loadComponent: () =>
      import("./features/customers/customers-page.component").then((m) => m.CustomersPageComponent),
  },
  {
    path: "rfqs",
    canActivate: [authGuard, operatorPortalGuard, requirePermission(CommercePermission.rfqView, CommercePermission.rfqRespond)],
    loadComponent: () =>
      import("./features/rfqs/rfqs-page.component").then((m) => m.RfqsPageComponent),
  },
  { path: "**", redirectTo: "dashboard" },
];
