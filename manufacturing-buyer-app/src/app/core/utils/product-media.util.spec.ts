import {
  categoryImageUrl,
  productCategoryKey,
  productCategoryLabel,
  productImageUrl,
  sortProducts,
  useFallbackImage,
} from "./product-media.util";

describe("product-media.util", () => {
  describe("productImageUrl / categoryImageUrl", () => {
    it("returns a self-contained SVG data URL (no third-party image host)", () => {
      expect(productImageUrl("FX-MANGO-SOFT")).toMatch(/^data:image\/svg\+xml;charset=utf-8,/);
      expect(categoryImageUrl("xoai")).toMatch(/^data:image\/svg\+xml;charset=utf-8,/);
    });

    it("shares artwork between products of one fruit and its category", () => {
      expect(productImageUrl("FX-MANGO-CHILI")).toBe(productImageUrl("FX-MANGO-SOFT"));
      expect(categoryImageUrl("xoai")).toBe(productImageUrl("FX-MANGO-SOFT"));
      expect(categoryImageUrl("chom")).toBe(productImageUrl("FX-RAMBUTAN"));
    });

    it("falls back to the orchard artwork for unknown SKUs and categories", () => {
      expect(productImageUrl("UNKNOWN")).toBe(categoryImageUrl("unknown"));
      expect(productImageUrl("UNKNOWN")).not.toBe(productImageUrl("FX-MIX"));
    });
  });

  describe("sortProducts", () => {
    const items = [
      { name: "Thơm", unitPrice: 79000 },
      { name: "Chôm chôm", effectiveUnitPrice: 98000, unitPrice: 1 },
      { name: "Xoài", unitPrice: 85000 },
      { name: "Ẩn giá" },
    ];

    it("keeps the original order by default and never mutates the input", () => {
      const copy = [...items];
      const sorted = sortProducts(items, "default");
      expect(sorted).toEqual(items);
      expect(sorted).not.toBe(items);
      sortProducts(items, "price-desc");
      expect(items).toEqual(copy);
    });

    it("sorts by the effective price, then the unit price, unpriced items as 0", () => {
      expect(sortProducts(items, "price-asc").map((item) => item.name)).toEqual(["Ẩn giá", "Thơm", "Xoài", "Chôm chôm"]);
      expect(sortProducts(items, "price-desc").map((item) => item.name)).toEqual(["Chôm chôm", "Xoài", "Thơm", "Ẩn giá"]);
    });

    it("sorts names with Vietnamese collation", () => {
      expect(sortProducts(items, "name").map((item) => item.name)).toEqual(
        [...items.map((item) => item.name)].sort((a, b) => a.localeCompare(b, "vi")),
      );
    });
  });

  describe("category by SKU", () => {
    const cases: [string, string, string][] = [
      ["FX-MANGO-CHILI", "Xoài sấy", "buyer.category.xoai"],
      ["FX-PINE-SOFT", "Thơm sấy", "buyer.category.thom"],
      ["FX-PASSION", "Chanh dây", "buyer.category.chanh-day"],
      ["FX-MIX", "Hỗn hợp", "buyer.category.mix"],
      ["FX-KUMQUAT", "Tắc mật ong", "buyer.category.tac"],
      ["FX-RAMBUTAN", "Chôm chôm", "buyer.category.chom"],
      ["OTHER-1", "Trái cây sấy", "buyer.category.mix"],
    ];
    for (const [sku, label, key] of cases) {
      it(`maps ${sku}`, () => {
        expect(productCategoryLabel(sku)).toBe(label);
        expect(productCategoryKey(sku)).toBe(key);
      });
    }
  });

  describe("useFallbackImage", () => {
    it("swaps a broken photo for the built-in artwork only once", () => {
      const img = document.createElement("img");
      img.src = "https://broken.invalid/x.jpg";
      useFallbackImage({ target: img } as unknown as Event, "FX-MIX");
      expect(img.getAttribute("src")).toBe(productImageUrl("FX-MIX"));
      expect(img.dataset["fallback"]).toBe("1");

      img.src = "https://broken.invalid/again.jpg";
      useFallbackImage({ target: img } as unknown as Event, "FX-MIX");
      expect(img.getAttribute("src")).toBe("https://broken.invalid/again.jpg");
    });

    it("ignores an event without a target", () => {
      expect(() => useFallbackImage({ target: null } as unknown as Event, "FX-MIX")).not.toThrow();
    });
  });
});
