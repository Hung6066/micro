import { Component, inject } from "@angular/core";
import { CommonModule } from "@angular/common";
import { Router, RouterModule } from "@angular/router";
import { BehaviorSubject, Observable, of } from "rxjs";
import { catchError, switchMap, tap } from "rxjs/operators";
import { AuthService } from "./core/services/auth.service";
import { TenantContextService } from "./core/services/tenant-context.service";
import { TenantSwitcherComponent } from "./core/components/tenant-switcher.component";
import { AdminPermissionsApiService } from "./core/services/admin-permissions-api.service";
import { SignInPromptComponent } from "./core/components/sign-in-prompt.component";
import { identityAccountSecurityUrl } from "./core/utils/identity-account-pages.util";
import {
  HisHopeBrandComponent,
  HisHopeAppShellComponent,
  HisHopeCommandPaletteComponent,
  HisHopeToastComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeI18nService,
  HisHopeLanguageSwitcherComponent,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { HisHopeOfflineBannerComponent } from "@his-hope/frontend-foundation/ui/shell";
import { HisHopePermissionService } from "@his-hope/frontend-foundation/auth";
import { HisHopeThemeService } from "@his-hope/frontend-foundation";

interface AdminNavItem {
  id: string;
  route: string;
  icon: string;
  labelKey: string;
  fallback: string;
  permission?: string;
  /** Platform-level surface that only group-HQ operators may open. */
  hqOnly?: boolean;
}

interface AdminNavSection {
  id: string;
  labelKey: string;
  fallback: string;
  items: readonly AdminNavItem[];
}

@Component({
  selector: "app-root",
  standalone: true,
  imports: [
    CommonModule,
    RouterModule,
    HisHopeAppShellComponent,
    HisHopeBrandComponent,
    HisHopeCommandPaletteComponent,
    HisHopeOfflineBannerComponent,
    HisHopeTranslatePipe,
    HisHopeLanguageSwitcherComponent,
    TenantSwitcherComponent,
    HisHopeToastComponent,
    SignInPromptComponent,
  ],
  templateUrl: "./app.component.html",
  styleUrls: ["./app.component.scss"],
})
export class AppComponent {
  readonly authService = inject(AuthService);
  readonly isAuthenticated$: Observable<boolean>;
  readonly isMobile$: Observable<boolean>;
  readonly sidenavOpened$ = new BehaviorSubject<boolean>(true);
  paletteOpen = false;
  userMenuOpen = false;
  readonly tenantContext = inject(TenantContextService);
  readonly tenantOptions$ = this.tenantContext.tenantOptions$;
  activeTenantKey: string | null = this.tenantContext.getActiveTenantKey();
  readonly navSections: readonly AdminNavSection[] = [
    {
      id: "overview",
      labelKey: "admin.menuOverview",
      fallback: "Overview",
      items: [
        {
          id: "dashboard",
          route: "/dashboard",
          icon: "dashboard",
          labelKey: "admin.dashboard",
          fallback: "Dashboard",
        },
        {
          id: "iam-overview",
          route: "/iam/overview",
          icon: "security",
          labelKey: "admin.iamOverview",
          fallback: "IAM overview",
          permission: "admin.roles.read",
        },
      ],
    },
    {
      id: "identities",
      labelKey: "admin.menuIdentities",
      fallback: "Identities",
      items: [
        {
          id: "workforce-users",
          route: "/iam/users",
          icon: "people",
          labelKey: "admin.workforceUsers",
          fallback: "Workforce users",
          permission: "admin.users.read",
        },
        {
          id: "groups",
          route: "/iam/groups",
          icon: "groups",
          labelKey: "admin.groups",
          fallback: "Groups",
          permission: "admin.roles.read",
        },
        {
          id: "roles",
          route: "/roles",
          icon: "badge",
          labelKey: "admin.roles",
          fallback: "Roles & permission catalog",
          permission: "admin.roles.read",
        },
        {
          id: "external-identities",
          route: "/iam/external-identities",
          icon: "public",
          labelKey: "admin.externalIdentities",
          fallback: "External identities",
          permission: "admin.roles.read",
        },
        {
          id: "service-principals",
          route: "/iam/service-principals",
          icon: "smart_toy",
          labelKey: "admin.servicePrincipals",
          fallback: "Service principals",
          permission: "admin.roles.read",
        },
        {
          id: "consents",
          route: "/consents",
          icon: "handshake",
          labelKey: "admin.consents",
          fallback: "User consents",
          permission: "admin.users.read",
        },
        {
          id: "identity-operations",
          route: "/identity-operations",
          icon: "manage_accounts",
          labelKey: "admin.identityOperations",
          fallback: "Lifecycle & incident operations",
          permission: "admin.users.read",
        },
      ],
    },
    {
      id: "applications",
      labelKey: "admin.menuApplications",
      fallback: "Applications",
      items: [
        {
          id: "oauth-clients",
          route: "/iam/clients",
          icon: "vpn_key",
          labelKey: "admin.oauthClients",
          fallback: "OAuth clients",
          permission: "admin.clients.read",
        },
        {
          id: "api-audiences",
          route: "/iam/api-audiences",
          icon: "api",
          labelKey: "admin.apiAudiences",
          fallback: "API audiences",
          permission: "admin.roles.read",
        },
        {
          id: "trusted-issuers",
          route: "/iam/trusted-issuers",
          icon: "verified_user",
          labelKey: "admin.trustedIssuers",
          fallback: "Trusted issuers",
          permission: "admin.roles.read",
        },
      ],
    },
    {
      id: "authorization",
      labelKey: "admin.menuAuthorization",
      fallback: "Authorization",
      items: [
        {
          id: "access-management",
          route: "/access-management",
          icon: "admin_panel_settings",
          labelKey: "admin.accessManagement",
          fallback: "Fine-grained access overview",
          permission: "admin.roles.read",
        },
        {
          id: "organizations-tenants",
          route: "/iam/scopes",
          icon: "account_tree",
          labelKey: "admin.organizationsTenants",
          fallback: "Organizations & tenants",
          permission: "admin.roles.read",
        },
        {
          id: "service-catalog",
          route: "/iam/services",
          icon: "apps",
          labelKey: "admin.services",
          fallback: "Service catalog",
          permission: "admin.roles.read",
        },
        {
          id: "permission-sets",
          route: "/iam/permission-sets",
          icon: "rule",
          labelKey: "admin.permissionSets",
          fallback: "Permission sets",
          permission: "admin.roles.read",
        },
        {
          id: "policies",
          route: "/iam/policies",
          icon: "policy",
          labelKey: "admin.policies",
          fallback: "Policies",
          permission: "admin.roles.read",
        },
        {
          id: "boundaries",
          route: "/iam/boundaries",
          icon: "border_style",
          labelKey: "admin.boundaries",
          fallback: "Boundaries",
          permission: "admin.roles.read",
        },
        {
          id: "resource-policies",
          route: "/iam/resource-policies",
          icon: "description",
          labelKey: "admin.resourcePolicies",
          fallback: "Resource policies",
          permission: "admin.roles.read",
        },
        {
          id: "assignments",
          route: "/iam/assignments",
          icon: "assignment_ind",
          labelKey: "admin.assignments",
          fallback: "Assignments",
          permission: "admin.roles.read",
        },
        {
          id: "workload-roles",
          route: "/iam/workload-roles",
          icon: "smart_toy",
          labelKey: "admin.workloadRoles",
          fallback: "Workload roles",
          permission: "admin.roles.read",
        },
      ],
    },
    {
      id: "access-governance",
      labelKey: "admin.menuAccessGovernance",
      fallback: "Access governance",
      items: [
        {
          id: "governance-workspace",
          route: "/iam/access-requests",
          icon: "fact_check",
          labelKey: "admin.governanceWorkspace",
          fallback: "Requests & reviews",
          permission: "admin.roles.read",
        },
        {
          id: "authorization-change-requests",
          route: "/iam/authorization-change-requests",
          icon: "fact_check",
          labelKey: "admin.authorizationChangeRequests",
          fallback: "Authorization change approvals",
          permission: "admin.roles.read",
        },
        {
          id: "jit-access",
          route: "/iam/jit-access",
          icon: "timer",
          labelKey: "admin.jitAccess",
          fallback: "JIT access requests",
          permission: "admin.roles.read",
        },
        {
          id: "break-glass",
          route: "/iam/break-glass",
          icon: "emergency",
          labelKey: "admin.breakGlass",
          fallback: "Break-glass access",
          permission: "admin.roles.read",
        },
        {
          id: "infra-audit",
          route: "/iam/infra-audit",
          icon: "policy",
          labelKey: "admin.infraAudit",
          fallback: "Infrastructure audit",
          permission: "admin.roles.read",
        },
        {
          id: "host-security",
          route: "/iam/security",
          icon: "security",
          labelKey: "admin.hostSecurity",
          fallback: "Security",
          permission: "admin.roles.read",
        },
        {
          id: "risk",
          route: "/iam/risk",
          icon: "speed",
          labelKey: "admin.risk",
          fallback: "Risk",
          permission: "admin.roles.read",
        },
        {
          id: "zero-trust-scorecard",
          route: "/iam/zero-trust",
          icon: "verified_user",
          labelKey: "admin.zeroTrustScorecard",
          fallback: "Zero Trust scorecard",
          permission: "admin.roles.read",
        },
        {
          id: "access-review-inventory",
          route: "/iam/zero-trust/access-review",
          icon: "fact_check",
          labelKey: "admin.accessReviewInventory",
          fallback: "Quarterly access review",
          permission: "admin.roles.read",
        },
        {
          id: "operator-devices",
          route: "/iam/zero-trust/devices",
          icon: "laptop",
          labelKey: "admin.operatorDevices",
          fallback: "Operator devices",
          permission: "admin.roles.read",
        },
        {
          id: "agent-root",
          route: "/iam/agent-root",
          icon: "admin_panel_settings",
          labelKey: "admin.agentRootAccess",
          fallback: "Agent root access",
          permission: "admin.roles.read",
        },
        {
          // No menu permission: any operator may request; IdentityService enforces roles.
          id: "db-access",
          route: "/iam/db-access",
          icon: "storage",
          labelKey: "admin.dbAccess",
          fallback: "Database access",
        },
      ],
    },
    {
      id: "sessions",
      labelKey: "admin.menuSessions",
      fallback: "Sessions & credentials",
      items: [
        {
          id: "active-sessions",
          route: "/iam/sessions",
          icon: "devices",
          labelKey: "admin.activeSessions",
          fallback: "Active sessions & revocation",
          permission: "admin.users.read",
        },
        {
          id: "workload-sessions",
          route: "/iam/workload-sessions",
          icon: "sync_lock",
          labelKey: "admin.workloadSessions",
          fallback: "Workload sessions",
          permission: "admin.roles.read",
        },
        {
          id: "mobile-operations",
          route: "/mobile-operations",
          icon: "phone_android",
          labelKey: "admin.mobileOperations",
          fallback: "Mobile devices",
          permission: "admin.users.read",
          hqOnly: true,
        },
      ],
    },
    {
      id: "analyzer",
      labelKey: "admin.menuAnalyzer",
      fallback: "Analyzer",
      items: [
        {
          id: "effective-access",
          route: "/iam/analyzer/effective-access",
          icon: "visibility",
          labelKey: "admin.effectiveAccess",
          fallback: "Effective access",
          permission: "admin.policy.simulate",
        },
        {
          id: "policy-simulator",
          route: "/iam/analyzer/policy-simulator",
          icon: "science",
          labelKey: "admin.policySimulator",
          fallback: "Policy simulator",
          permission: "admin.policy.simulate",
        },
        {
          id: "new-access-diff",
          route: "/iam/analyzer/access-diff",
          icon: "compare_arrows",
          labelKey: "admin.newAccessDiff",
          fallback: "New-access diff",
          permission: "admin.policy.simulate",
        },
        {
          id: "unused-permissions",
          route: "/iam/analyzer/unused-permissions",
          icon: "find_in_page",
          labelKey: "admin.unusedPermissions",
          fallback: "Unused permissions",
          permission: "admin.policy.simulate",
        },
      ],
    },
    {
      id: "audit-integrations",
      labelKey: "admin.menuAuditIntegrations",
      fallback: "Audit & integrations",
      items: [
        {
          id: "identity-capabilities",
          route: "/identity-capabilities",
          icon: "admin_panel_settings",
          labelKey: "admin.identityCapabilities",
          fallback: "Integration, posture & audit controls",
          permission: "admin.settings.read",
          hqOnly: true,
        },
        {
          id: "database-platform",
          route: "/database-platform",
          icon: "storage",
          labelKey: "admin.databasePlatform",
          fallback: "Database platform",
          permission: "admin.settings.read",
          hqOnly: true,
        },
      ],
    },
  ];
  private readonly i18n: HisHopeI18nService;
  get commands() {
    this.i18n.locale();
    const keywords: Record<string, string[]> = {
      dashboard: ["overview", "health"],
      clients: ["oidc", "oauth", "applications"],
      users: ["accounts", "lifecycle"],
      roles: ["permissions", "templates", "rbac"],
      consents: ["delegated", "oauth"],
      "access-management": ["rbac", "abac", "reviews", "sod"],
      "iam-control-plane": [
        "iam",
        "organizations",
        "tenants",
        "accounts",
        "environments",
        "groups",
        "permission sets",
        "boundaries",
        "resource policies",
        "access requests",
        "reviews",
        "jit",
        "break glass",
        "analyzer",
      ],
      "security-providers": ["federation", "saml", "scim", "entra", "google"],
      "identity-capabilities": ["audit", "posture", "provisioning", "ssf"],
      "identity-operations": ["sessions", "mfa", "import", "reconcile"],
      "mobile-operations": ["device", "mobile", "push"],
      "database-platform": ["database", "continuity"],
    };
    return this.navSections.flatMap((section) =>
      this.visibleNavItems(section).map((item) => ({
        id: item.id,
        label: this.i18n.t(item.labelKey, item.fallback),
        keywords: keywords[item.id] ?? [],
      })),
    );
  }
  private readonly isMobileSubject = new BehaviorSubject<boolean>(
    window.innerWidth <= 768,
  );
  private readonly router = inject(Router);
  private readonly themeService = inject(HisHopeThemeService);
  private readonly permissionsApi = inject(AdminPermissionsApiService);
  private readonly permissionService = inject(HisHopePermissionService);

  constructor(i18n: HisHopeI18nService) {
    this.i18n = i18n;
    this.isAuthenticated$ = this.authService.isAuthenticated$;
    this.isMobile$ = this.isMobileSubject.asObservable();
    this.isAuthenticated$
      .pipe(
        switchMap((isAuthenticated) => {
          if (!isAuthenticated) {
            this.permissionService.clear();
            return of(null);
          }
          return this.permissionsApi.getCurrent().pipe(
            tap((result) => {
              this.permissionService.setSnapshot(result);
              this.tenantContext.initialize().subscribe();
            }),
            catchError(() => of(null)),
          );
        }),
      )
      .subscribe();

    this.tenantContext.activeTenantKey$.subscribe((tenantKey) => {
      this.activeTenantKey = tenantKey;
    });

    const mediaQuery = window.matchMedia("(max-width: 768px)");
    const handleChange = (e: MediaQueryListEvent | MediaQueryList): void => {
      const mobile = e.matches;
      this.isMobileSubject.next(mobile);
      this.sidenavOpened$.next(!mobile);
    };
    handleChange(mediaQuery);
    mediaQuery.addEventListener(
      "change",
      handleChange as (e: MediaQueryListEvent) => void,
    );
  }

  isNavItemVisible(item: AdminNavItem): boolean {
    if (item.hqOnly && !this.tenantContext.isGroupHqOperator()) return false;
    if (!item.permission) return true;
    if (!this.permissionService.hasSnapshot()) return false;
    return this.permissionService.has(item.permission);
  }

  visibleNavItems(section: AdminNavSection): readonly AdminNavItem[] {
    return section.items.filter((item) => this.isNavItemVisible(item));
  }

  routePath(route: string): string {
    return route.split("?", 1)[0];
  }

  routeQuery(route: string): Record<string, string> | null {
    const query = route.split("?")[1];
    if (!query) return null;
    return Object.fromEntries(new URLSearchParams(query).entries());
  }

  onTenantChange(tenantKey: string | null): void {
    this.tenantContext.setActiveTenant(tenantKey);
  }

  toggleSidenav(): void {
    this.sidenavOpened$.next(!this.sidenavOpened$.value);
  }

  onLogout(): void {
    this.userMenuOpen = false;
    this.authService.logout();
  }

  /** Self-service "Your devices" page (any signed-in user). */
  openMyDevices(): void {
    this.userMenuOpen = false;
    void this.router.navigateByUrl("/account/devices");
  }

  /**
   * Self-service "Account security" on IdentityService (MFA, passkeys, recovery codes,
   * sessions, password): a server page on the identity origin, opened in a new tab.
   */
  openAccountSecurity(): void {
    this.userMenuOpen = false;
    window.open(identityAccountSecurityUrl(), "_blank", "noopener");
  }

  onLogin(): void {
    this.userMenuOpen = false;
    this.authService.login();
  }

  toggleUserMenu(): void {
    this.userMenuOpen = !this.userMenuOpen;
  }

  toggleTheme(): void {
    this.themeService.setTheme(
      this.themeService.resolvedTheme() === "dark" ? "light" : "dark",
    );
  }
  onCommand(id: string): void {
    const item = this.navSections
      .flatMap((section) => section.items)
      .find((candidate) => candidate.id === id);
    this.router.navigateByUrl(item?.route ?? "/dashboard");
  }
}
