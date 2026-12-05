import { CurrencyPipe } from "@angular/common";
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { HttpErrorResponse } from "@angular/common/http";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { forkJoin } from "rxjs";
import {
  CommerceAdminProduct,
  CommerceApiService,
  ManufacturingCatalogProduct,
  UpsertCommerceProductRequest, emptyFoodLabel, FoodLabel, REQUIRED_FOOD_LABEL_FIELDS } from "../../core/services/commerce-api.service";
import { ContentApiService } from "../../core/services/content-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

const MAX_GALLERY_IMAGES = 8;

/** Error codes returned by CommerceCatalogAdminEndpoints; each has an operator.products.error.* text. */
const KNOWN_ERRORS = new Set([
  "invalid_sku", "invalid_name", "invalid_description", "invalid_price", "invalid_min_order_qty",
  "invalid_category_or_pack_size", "invalid_sales_uom", "invalid_image_url", "invalid_gallery",
  "sku_exists", "sku_immutable", "not_found", "manufacturing_catalog_not_synced",
  "sku_not_in_manufacturing", "sku_inactive_in_manufacturing", "concurrency_conflict",
]);

type StatusFilter = "all" | "active" | "inactive" | "attention";

function emptyDraft(): UpsertCommerceProductRequest {
  return {
    sku: "", name: "", description: "", unitPrice: 0, wholesaleUnitPrice: 0, minOrderQty: 1,
    supportsPrivateLabel: false, supportsExport: false, category: "", packSize: "",
    imageUrl: "", galleryImageUrls: [], isActive: true, salesUomCode: "", foodLabel: emptyFoodLabel(),
  };
}

/**
 * Selling catalog for manufacturing-buyer-app. ManufacturingService owns SKU, name, base unit and
 * whether a product is still made; this page only adds the web side (prices, media, sales unit).
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CurrencyPipe, FormsModule, HisHopeActionButtonComponent, HisHopePageHeaderComponent,
    HisHopePageLayoutComponent, HisHopeSelectComponent, HisHopeStateComponent, HisHopeTranslatePipe,
  ],
  templateUrl: "./products-page.component.html",
  styleUrl: "./products-page.component.scss",
})
export class ProductsPageComponent implements OnInit {
  readonly foodLabelFields: (keyof FoodLabel)[] = ["netContent", "ingredients", "allergens", "usage", "storage", "shelfLife", "origin", "manufacturer", "foodSafetyDeclaration"];
  readonly requiredFoodLabel = new Set<keyof FoodLabel>(REQUIRED_FOOD_LABEL_FIELDS);

  /** Required label fields still empty in the form (shown as a warning; the label must match the real pack). */
  missingLabel(): string[] {
    return REQUIRED_FOOD_LABEL_FIELDS.filter((field) => !this.draft.foodLabel?.[field]?.trim());
  }

  private readonly api = inject(CommerceApiService);
  private readonly content = inject(ContentApiService);
  private readonly tenant = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly destroyRef = inject(DestroyRef);

  readonly maxGallery = MAX_GALLERY_IMAGES;
  readonly loading = signal(true);
  readonly loadError = signal("");
  readonly products = signal<CommerceAdminProduct[]>([]);
  readonly catalog = signal<ManufacturingCatalogProduct[]>([]);
  readonly catalogSynced = signal(true);
  readonly search = signal("");
  readonly statusFilter = signal<StatusFilter>("all");

  readonly editingId = signal<string | null>(null);
  readonly editorOpen = signal(false);
  readonly saving = signal(false);
  readonly uploading = signal<"main" | "gallery" | null>(null);
  readonly formError = signal("");
  readonly statusKey = signal("");
  draft: UpsertCommerceProductRequest = emptyDraft();

  readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const status = this.statusFilter();
    return this.products().filter((row) => {
      const p = row.product;
      if (term && !`${p.sku} ${p.name} ${p.category ?? ""}`.toLowerCase().includes(term)) return false;
      if (status === "active") return p.isActive;
      if (status === "inactive") return !p.isActive;
      if (status === "attention") return this.needsAttention(row);
      return true;
    });
  });

  readonly attentionCount = computed(() => this.products().filter((row) => this.needsAttention(row)).length);

  /** Factory SKUs that are active and not yet on sale: the only ones a new product can use. */
  readonly availableSkus = computed(() => {
    const used = new Set(this.products().map((row) => row.product.sku.toUpperCase()));
    return this.catalog().filter((item) => item.active && !used.has(item.sku.toUpperCase()));
  });

  get subtitle(): string {
    this.i18n.locale();
    return this.i18n.t("operator.products.subtitle", "Prices, images and sales units for the buyer web. SKU, name and base unit come from the factory.");
  }

  ngOnInit(): void {
    this.tenant.activeTenantKey$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reload());
  }

  reload(): void {
    this.loading.set(true);
    this.loadError.set("");
    forkJoin({ products: this.api.getAdminProducts(), catalog: this.api.getManufacturingCatalog() })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ products, catalog }) => {
          this.products.set(products.items ?? []);
          this.catalogSynced.set(products.manufacturingCatalogSynced);
          this.catalog.set(catalog.items ?? []);
          this.loading.set(false);
        },
        error: (err) => {
          this.loadError.set(this.errorKey(err, "operator.products.error.load"));
          this.loading.set(false);
        },
      });
  }

  needsAttention(row: CommerceAdminProduct): boolean {
    return row.product.isActive && (!row.linkedToManufacturing || row.manufacturingActive === false);
  }

  startNew(): void {
    this.editingId.set(null);
    this.draft = emptyDraft();
    this.formError.set("");
    this.statusKey.set("");
    this.editorOpen.set(true);
  }

  /** Version of the product when the editor opened (If-Match on save). */
  private editingVersion: number | undefined;

  edit(row: CommerceAdminProduct): void {
    const p = row.product;
    this.editingId.set(p.id);
    this.editingVersion = p.version;
    this.draft = {
      sku: p.sku, name: p.name, description: p.description ?? "", unitPrice: p.unitPrice,
      wholesaleUnitPrice: p.wholesaleUnitPrice, minOrderQty: p.minOrderQty,
      supportsPrivateLabel: p.supportsPrivateLabel, supportsExport: p.supportsExport,
      category: p.category ?? "", packSize: p.packSize ?? "", imageUrl: p.imageUrl ?? "",
      galleryImageUrls: [...(p.galleryImageUrls ?? [])], isActive: p.isActive,
      salesUomCode: p.salesUomCode ?? row.baseUomCode ?? "",
      foodLabel: { ...emptyFoodLabel(), ...(p.foodLabel ?? {}) },
    };
    this.formError.set("");
    this.statusKey.set("");
    this.editorOpen.set(true);
  }

  closeEditor(): void {
    this.editorOpen.set(false);
    this.editingId.set(null);
  }

  /** Picking a factory SKU pre-fills the web name and sales unit from the factory master. */
  onSkuPicked(sku: string): void {
    this.draft.sku = sku;
    const item = this.catalog().find((candidate) => candidate.sku === sku);
    if (!item) return;
    if (!this.draft.name.trim()) this.draft.name = item.name;
    if (!this.draft.salesUomCode.trim()) this.draft.salesUomCode = item.baseUomCode;
  }

  /** Factory row for the SKU being edited, if Commerce has mirrored it. */
  factoryRow(): ManufacturingCatalogProduct | undefined {
    const sku = this.draft.sku.toUpperCase();
    return this.catalog().find((item) => item.sku.toUpperCase() === sku);
  }

  onImageSelected(event: Event, target: "main" | "gallery"): void {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = "";
    if (!files.length) return;
    if (target === "gallery" && this.draft.galleryImageUrls.length + files.length > MAX_GALLERY_IMAGES) {
      this.formError.set("operator.products.error.invalid_gallery");
      return;
    }
    this.uploading.set(target);
    this.formError.set("");
    forkJoin(files.slice(0, target === "main" ? 1 : files.length).map((file) => this.content.uploadMedia(file)))
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (assets) => {
          const urls = assets.map((asset) => asset.publicUrl);
          if (target === "main") this.draft.imageUrl = urls[0] ?? this.draft.imageUrl;
          else this.draft.galleryImageUrls = [...this.draft.galleryImageUrls, ...urls];
          this.uploading.set(null);
        },
        error: (err) => {
          this.formError.set(this.errorKey(err, "operator.products.error.upload"));
          this.uploading.set(null);
        },
      });
  }

  removeGalleryImage(url: string): void {
    this.draft.galleryImageUrls = this.draft.galleryImageUrls.filter((candidate) => candidate !== url);
  }

  makeMainImage(url: string): void {
    const previous = this.draft.imageUrl;
    this.draft.imageUrl = url;
    this.draft.galleryImageUrls = this.draft.galleryImageUrls
      .filter((candidate) => candidate !== url)
      .concat(previous ? [previous] : [])
      .slice(0, MAX_GALLERY_IMAGES);
  }

  save(): void {
    const error = this.validate();
    if (error) {
      this.formError.set(error);
      return;
    }
    const body: UpsertCommerceProductRequest = {
      ...this.draft,
      unitPrice: Number(this.draft.unitPrice),
      wholesaleUnitPrice: Number(this.draft.wholesaleUnitPrice),
      minOrderQty: Number(this.draft.minOrderQty),
    };
    const id = this.editingId();
    this.saving.set(true);
    this.formError.set("");
    (id ? this.api.updateProduct(id, body, this.editingVersion) : this.api.createProduct(body))
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.saving.set(false);
          this.statusKey.set(id ? "operator.products.saved" : "operator.products.created");
          this.editorOpen.set(false);
          this.editingId.set(null);
          this.reload();
        },
        error: (err) => {
          this.formError.set(this.errorKey(err, "operator.products.error.save"));
          this.saving.set(false);
        },
      });
  }

  /** Same rules as the API, checked first so the operator sees the problem without a round trip. */
  private validate(): string {
    const d = this.draft;
    if (!d.sku.trim()) return "operator.products.error.invalid_sku";
    if (!d.name.trim()) return "operator.products.error.invalid_name";
    const unit = Number(d.unitPrice);
    const wholesale = Number(d.wholesaleUnitPrice);
    if (!(unit > 0) || wholesale < 0 || wholesale > unit) return "operator.products.error.invalid_price";
    const moq = Number(d.minOrderQty);
    if (!Number.isInteger(moq) || moq < 1) return "operator.products.error.invalid_min_order_qty";
    return "";
  }

  private errorKey(err: unknown, fallback: string): string {
    const code = err instanceof HttpErrorResponse ? (err.error?.errorCode as string | undefined) : undefined;
    return code && KNOWN_ERRORS.has(code) ? `operator.products.error.${code}` : fallback;
  }
}
