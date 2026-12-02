import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { ActivatedRoute, Router, RouterLink } from "@angular/router";
import { Title } from "@angular/platform-browser";
import { MatIconModule } from "@angular/material/icon";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ProductCardComponent } from "../../core/components/product-card.component";
import { StoreProduct, StorefrontService } from "../../core/services/storefront.service";

type SortKey = "featured" | "price-asc" | "price-desc" | "name";

interface Facet {
  key: string;
  count: number;
}

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, MatIconModule, HisHopeTranslatePipe, ProductCardComponent],
  templateUrl: "./catalog-page.component.html",
  styleUrls: ["./catalog-page.component.scss"],
})
export class CatalogPageComponent implements OnInit {
  private readonly storefront = inject(StorefrontService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly title = inject(Title);
  readonly i18n = inject(HisHopeI18nService);

  readonly products = signal<StoreProduct[]>([]);
  readonly loading = signal(true);
  readonly error = signal("");
  readonly query = signal("");
  readonly categories = signal<string[]>([]);
  readonly exportOnly = signal(false);
  readonly oemOnly = signal(false);
  readonly sort = signal<SortKey>("featured");
  readonly filtersOpen = signal(false);
  readonly skeletons = [1, 2, 3, 4, 5, 6];

  readonly sortOptions: { value: SortKey; label: string }[] = [
    { value: "featured", label: "buyer.catalog.sort.default" },
    { value: "price-asc", label: "buyer.catalog.sort.priceAsc" },
    { value: "price-desc", label: "buyer.catalog.sort.priceDesc" },
    { value: "name", label: "buyer.catalog.sort.name" },
  ];

  readonly categoryFacets = computed<Facet[]>(() => {
    const counts = new Map<string, number>();
    for (const product of this.products()) counts.set(product.categoryKey, (counts.get(product.categoryKey) ?? 0) + 1);
    return [...counts].map(([key, count]) => ({ key, count }));
  });

  readonly filtered = computed(() => {
    const q = this.query().trim().toLowerCase();
    const cats = this.categories();
    const items = this.products().filter(
      (product) =>
        (!q || `${product.name} ${product.sku} ${product.description}`.toLowerCase().includes(q)) &&
        (!cats.length || cats.includes(product.categoryKey)) &&
        (!this.exportOnly() || product.supportsExport) &&
        (!this.oemOnly() || product.supportsPrivateLabel),
    );
    switch (this.sort()) {
      case "price-asc":
        return [...items].sort((a, b) => a.price - b.price);
      case "price-desc":
        return [...items].sort((a, b) => b.price - a.price);
      case "name":
        return [...items].sort((a, b) => a.name.localeCompare(b.name, "vi"));
      default:
        return items;
    }
  });

  readonly activeFilterCount = computed(
    () => this.categories().length + (this.exportOnly() ? 1 : 0) + (this.oemOnly() ? 1 : 0),
  );

  ngOnInit(): void {
    this.title.setTitle(`${this.i18n.t("buyer.catalog.title")} | Nacoms`);
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      this.query.set(params.get("q") ?? "");
      this.categories.set(params.getAll("cat"));
      this.exportOnly.set(params.get("export") === "1");
      this.oemOnly.set(params.get("oem") === "1");
      const sort = params.get("sort") as SortKey | null;
      this.sort.set(sort && this.sortOptions.some((option) => option.value === sort) ? sort : "featured");
    });

    this.storefront.products().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (items) => {
        this.products.set(items);
        this.loading.set(false);
      },
      error: () => {
        this.error.set("buyer.catalog.error");
        this.loading.set(false);
      },
    });
  }

  toggleCategory(key: string): void {
    const current = this.categories();
    this.navigate({ cat: current.includes(key) ? current.filter((value) => value !== key) : [...current, key] });
  }

  setFlag(name: "export" | "oem", on: boolean): void {
    this.navigate({ [name]: on ? "1" : null });
  }

  setSort(value: SortKey): void {
    this.navigate({ sort: value === "featured" ? null : value });
  }

  clearQuery(): void {
    this.navigate({ q: null });
  }

  clearAll(): void {
    this.navigate({ cat: [], export: null, oem: null, q: null });
  }

  private navigate(queryParams: Record<string, string | string[] | null>): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams,
      queryParamsHandling: "merge",
      replaceUrl: true,
    });
  }
}
