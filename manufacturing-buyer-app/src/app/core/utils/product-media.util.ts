/**
 * Built-in artwork used until a product has its own photos (uploaded in the operator app and
 * returned as imageUrl / galleryImageUrls). Self-contained SVG: no third-party image host.
 */
type Palette = readonly [string, string, string];

const PALETTES: Record<string, Palette> = {
  mango: ["#ffb703", "#fb8500", "#ffe8a3"],
  pineapple: ["#f9d423", "#7cb518", "#fff3b0"],
  passion: ["#9d4edd", "#ffb703", "#f3d9ff"],
  mix: ["#ef476f", "#ffd166", "#ffe3ea"],
  kumquat: ["#ff9f1c", "#2a9d8f", "#ffe5c2"],
  rambutan: ["#d62828", "#80b918", "#ffd6d6"],
  orchard: ["#2d6a4f", "#95d5b2", "#d8f3dc"],
};

function artwork(palette: Palette, w: number, h: number): string {
  const [a, b, c] = palette;
  const r = Math.min(w, h);
  const svg =
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${w} ${h}" preserveAspectRatio="xMidYMid slice">` +
    `<defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="${c}"/><stop offset="1" stop-color="${a}"/></linearGradient>` +
    `<radialGradient id="f" cx=".35" cy=".35" r=".7"><stop offset="0" stop-color="${a}"/><stop offset="1" stop-color="${b}"/></radialGradient></defs>` +
    `<rect width="${w}" height="${h}" fill="url(#g)"/>` +
    `<circle cx="${w * 0.78}" cy="${h * 0.2}" r="${r * 0.32}" fill="#fff" opacity=".18"/>` +
    `<circle cx="${w * 0.12}" cy="${h * 0.9}" r="${r * 0.26}" fill="#fff" opacity=".14"/>` +
    `<ellipse cx="${w / 2}" cy="${h * 0.56}" rx="${r * 0.3}" ry="${r * 0.26}" fill="url(#f)"/>` +
    `<ellipse cx="${w / 2 - r * 0.09}" cy="${h * 0.48}" rx="${r * 0.08}" ry="${r * 0.05}" fill="#fff" opacity=".45"/>` +
    `<path d="M${w / 2} ${h * 0.56 - r * 0.26} q ${r * 0.06} ${-r * 0.12} ${r * 0.16} ${-r * 0.12}" stroke="#2d6a4f" stroke-width="${r * 0.025}" fill="none" stroke-linecap="round"/>` +
    `</svg>`;
  return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
}

const art = (palette: keyof typeof PALETTES, w = 900, h = w) => artwork(PALETTES[palette], w, h);

const PRODUCT_IMAGES: Record<string, string> = {
  "FX-MANGO-SOFT": art("mango"),
  "FX-MANGO-CHILI": art("mango"),
  "FX-PINE-SOFT": art("pineapple"),
  "FX-PINE-CHILI": art("pineapple"),
  "FX-PASSION": art("passion"),
  "FX-MIX": art("mix"),
  "FX-KUMQUAT": art("kumquat"),
  "FX-RAMBUTAN": art("rambutan"),
};

const CATEGORY_IMAGES: Record<string, string> = {
  xoai: PRODUCT_IMAGES["FX-MANGO-SOFT"],
  thom: PRODUCT_IMAGES["FX-PINE-SOFT"],
  "chanh-day": PRODUCT_IMAGES["FX-PASSION"],
  mix: PRODUCT_IMAGES["FX-MIX"],
  tac: PRODUCT_IMAGES["FX-KUMQUAT"],
  chom: PRODUCT_IMAGES["FX-RAMBUTAN"],
};

export function productImageUrl(sku: string): string {
  return PRODUCT_IMAGES[sku] ?? art("orchard");
}

export function categoryImageUrl(categoryId: string): string {
  return CATEGORY_IMAGES[categoryId] ?? art("orchard");
}

const U = (palette: keyof typeof PALETTES, w: number) => art(palette, w, Math.round(w * 0.56));

export const HERO_SLIDES = [
  {
    id: "story",
    image: U("orchard", 1600),
    eyebrow: "buyer.home.hero.story.eyebrow",
    title: "buyer.home.hero.story.title",
    subtitle: "buyer.home.hero.story.subtitle",
  },
  {
    id: "mango",
    image: U("mango", 1600),
    eyebrow: "buyer.home.hero.mango.eyebrow",
    title: "buyer.home.hero.mango.title",
    subtitle: "buyer.home.hero.mango.subtitle",
  },
  {
    id: "process",
    image: U("pineapple", 1600),
    eyebrow: "buyer.home.hero.process.eyebrow",
    title: "buyer.home.hero.process.title",
    subtitle: "buyer.home.hero.process.subtitle",
  },
] as const;

export const FEATURED_PRODUCTS = [
  { sku: "FX-MANGO-SOFT", name: "Xoài sấy dẻo", unitPrice: 85000 },
  { sku: "FX-MANGO-CHILI", name: "Xoài sấy muối ớt", unitPrice: 85000 },
  { sku: "FX-PINE-SOFT", name: "Thơm sấy dẻo", unitPrice: 79000 },
  { sku: "FX-PINE-CHILI", name: "Thơm sấy muối ớt", unitPrice: 79000 },
  { sku: "FX-PASSION", name: "Chanh dây sấy dẻo", unitPrice: 89000 },
  { sku: "FX-MIX", name: "Trái cây sấy hỗn hợp", unitPrice: 95000 },
  { sku: "FX-KUMQUAT", name: "Tắc sấy mật ong", unitPrice: 92000 },
  { sku: "FX-RAMBUTAN", name: "Chôm chôm sấy dẻo", unitPrice: 98000 },
] as const;

export const FOUNDER_STORY = {
  title: "Câu chuyện Nacoms",
  body:
    "Một lần tình cờ founder lang thang ở Đồng Tháp, ngạc nhiên trước cánh đồng xoài trĩu quả và sự sum suê của trái cây miền Tây. Từ đó, Nacoms ra đời với mong muốn mang nông sản Việt đến gần hơn với người tiêu dùng — qua dòng trái cây sấy dẻo chất lượng cao.",
  image: art("orchard", 1000, 800),
};

export const BLOG_POSTS = [
  {
    title: "Giới thiệu chôm chôm sấy dẻo — món lạ từ Nacoms",
    date: "15/08/2026",
    category: "Sản phẩm",
    excerpt: "Nhiều khách hàng ngạc nhiên, tò mò và cuối cùng là thích thú với chôm chôm sấy dẻo.",
    image: PRODUCT_IMAGES["FX-RAMBUTAN"],
  },
  {
    title: "Thơm sấy dẻo — chua thanh, dai dai sần sật",
    date: "02/07/2026",
    category: "Sản phẩm",
    excerpt: "Làm từ thơm tươi, loại bỏ nước bằng phương pháp sấy lạnh giữ nguyên vị.",
    image: PRODUCT_IMAGES["FX-PINE-SOFT"],
  },
  {
    title: "Ra mắt trái cây sấy hỗn hợp — phối vị miền Tây",
    date: "20/06/2026",
    category: "Tin mới",
    excerpt: "Mix xoài, chanh dây, thơm — thích hợp làm quà tặng và snack văn phòng.",
    image: PRODUCT_IMAGES["FX-MIX"],
  },
] as const;

export type ProductSort = "default" | "price-asc" | "price-desc" | "name";

function catalogPrice(item: { unitPrice?: number; effectiveUnitPrice?: number }): number {
  return item.effectiveUnitPrice ?? item.unitPrice ?? 0;
}

export function sortProducts<T extends { name: string; unitPrice?: number; effectiveUnitPrice?: number }>(
  items: T[],
  sort: ProductSort,
): T[] {
  const copy = [...items];
  switch (sort) {
    case "price-asc":
      return copy.sort((a, b) => catalogPrice(a) - catalogPrice(b));
    case "price-desc":
      return copy.sort((a, b) => catalogPrice(b) - catalogPrice(a));
    case "name":
      return copy.sort((a, b) => a.name.localeCompare(b.name, "vi"));
    default:
      return copy;
  }
}

export function productCategoryLabel(sku: string): string {
  if (sku.startsWith("FX-MANGO")) return "Xoài sấy";
  if (sku.startsWith("FX-PINE")) return "Thơm sấy";
  if (sku === "FX-PASSION") return "Chanh dây";
  if (sku === "FX-MIX") return "Hỗn hợp";
  if (sku === "FX-KUMQUAT") return "Tắc mật ong";
  if (sku === "FX-RAMBUTAN") return "Chôm chôm";
  return "Trái cây sấy";
}

export function productCategoryKey(sku: string): string {
  if (sku.startsWith("FX-MANGO")) return "buyer.category.xoai";
  if (sku.startsWith("FX-PINE")) return "buyer.category.thom";
  if (sku === "FX-PASSION") return "buyer.category.chanh-day";
  if (sku === "FX-MIX") return "buyer.category.mix";
  if (sku === "FX-KUMQUAT") return "buyer.category.tac";
  if (sku === "FX-RAMBUTAN") return "buyer.category.chom";
  return "buyer.category.mix";
}

/**
 * <img (error)> handler: swap a broken product photo (e.g. a dead third-party URL stored in the
 * catalog) for the built-in artwork, once.
 */
export function useFallbackImage(event: Event, sku: string): void {
  const img = event.target as HTMLImageElement | null;
  if (!img || img.dataset["fallback"]) return;
  img.dataset["fallback"] = "1";
  img.src = productImageUrl(sku);
}
