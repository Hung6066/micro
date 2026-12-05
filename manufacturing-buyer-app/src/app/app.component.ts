import { Component, OnInit, inject, signal } from "@angular/core";
import { CommonModule } from "@angular/common";
import { Router, RouterModule, NavigationEnd } from "@angular/router";
import { FormsModule } from "@angular/forms";
import { MatIconModule } from "@angular/material/icon";
import { MatButtonModule } from "@angular/material/button";
import { Observable, filter } from "rxjs";
import { AuthService } from "./core/services/auth.service";
import { CartService } from "./core/services/cart.service";
import { BuyerOrganizationService, PERSONAL } from "./core/services/buyer-organization.service";
import {
  HisHopeOfflineBannerComponent,
  HisHopeToastComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeThemeService } from "@his-hope/frontend-foundation";
import {
  HisHopeLanguageSwitcherComponent,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { NewsletterSignupComponent } from "./core/components/newsletter-signup.component";
import { MerchantInfoComponent } from "./core/components/merchant-info.component";
import { CONTACT_PAGE_PATH, LEGAL_PAGES, MERCHANT, telHref } from "./core/legal/merchant";

interface NavItem {
  route: string;
  label: string;
  fragment?: string;
}

interface CategoryLink {
  id: string;
  label: string;
  icon: string;
}

@Component({
  selector: "app-root",
  standalone: true,
  imports: [
    CommonModule,
    RouterModule,
    FormsModule,
    MatIconModule,
    MatButtonModule,
    HisHopeOfflineBannerComponent,
    HisHopeToastComponent,
    HisHopeLanguageSwitcherComponent,
    HisHopeTranslatePipe,
    NewsletterSignupComponent,
    MerchantInfoComponent,
  ],
  templateUrl: "./app.component.html",
  styleUrls: ["./app.component.scss"],
})
export class AppComponent implements OnInit {
  readonly authService = inject(AuthService);
  readonly cart = inject(CartService);
  readonly organizations = inject(BuyerOrganizationService);
  readonly personal = PERSONAL;
  readonly theme = inject(HisHopeThemeService);
  readonly isAuthenticated$: Observable<boolean> = this.authService.isAuthenticated$;
  readonly mobileMenuOpen = signal(false);
  readonly userMenuOpen = signal(false);
  readonly searchQuery = signal("");
  readonly isHome = signal(true);
  readonly merchant = MERCHANT;
  readonly hotlineHref = telHref(MERCHANT.hotline);
  readonly legalPages = LEGAL_PAGES;
  readonly contactPath = CONTACT_PAGE_PATH;

  /** Category chips open the catalog filtered by that category. */
  readonly categoryLinks: readonly CategoryLink[] = [
    { id: "xoai", label: "buyer.category.xoai", icon: "eco" },
    { id: "thom", label: "buyer.category.thom", icon: "spa" },
    { id: "chanh-day", label: "buyer.category.chanh-day", icon: "local_florist" },
    { id: "mix", label: "buyer.category.mix", icon: "breakfast_dining" },
    { id: "tac", label: "buyer.category.tac", icon: "brightness_5" },
    { id: "chom", label: "buyer.category.chom", icon: "forest" },
  ];

  /** Storefront navigation; account pages (orders, profile) live in the account menu. */
  readonly navItems: readonly NavItem[] = [
    { route: "/home", label: "buyer.nav.home" },
    { route: "/catalog", label: "buyer.nav.catalog" },
    { route: "/rfq", label: "buyer.nav.rfq" },
    { route: "/cooperation", label: "buyer.nav.cooperation" },
    { route: "/blog", label: "buyer.nav.blog" },
    { route: "/home", label: "buyer.nav.story", fragment: "cau-chuyen" },
  ];

  private readonly router = inject(Router);

  constructor() {
    this.router.events
      .pipe(filter((event) => event instanceof NavigationEnd))
      .subscribe(() => {
        const url = this.router.url;
        this.isHome.set(url.startsWith("/home") || url === "/");
        this.mobileMenuOpen.set(false);
        this.userMenuOpen.set(false);
        if (url.startsWith("/catalog")) {
          this.searchQuery.set(this.router.parseUrl(url).queryParams["q"] ?? "");
        }
      });
  }

  ngOnInit(): void {
    this.organizations.load();
    this.cart.load().subscribe();
  }

  onLogin(returnUrl?: string): void {
    this.userMenuOpen.set(false);
    this.authService.login(returnUrl ?? this.router.url);
  }

  onLogout(): void {
    this.userMenuOpen.set(false);
    this.authService.logout();
  }

  toggleUserMenu(): void {
    this.userMenuOpen.update((open) => !open);
  }

  toggleMobileMenu(): void {
    this.mobileMenuOpen.update((open) => !open);
  }

  toggleTheme(): void {
    this.theme.setTheme(this.theme.resolvedTheme() === "dark" ? "light" : "dark");
  }

  toggleContrast(): void {
    this.theme.setHighContrast(!this.theme.highContrast());
  }

  submitSearch(): void {
    const query = this.searchQuery().trim();
    void this.router.navigate(["/catalog"], { queryParams: query ? { q: query } : {} });
  }
}
