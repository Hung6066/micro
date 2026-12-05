import { DEFAULT_HIS_HOPE_TYPOGRAPHY_SCALE } from "@his-hope/frontend-foundation/contracts";
import {
  HisHopeDesignPreset,
  HisHopeDesignPresetId,
  HisHopePresetTokens,
} from "./design-preset.model";
import type { HisHopeTypographyScale } from "@his-hope/frontend-foundation/contracts";

type PresetTypographyOverrides = {
  body?: string;
  display?: string;
  mono?: string;
  scale?: Partial<HisHopeTypographyScale>;
  weight?: string;
  lineHeight?: string;
  lineHeightTight?: string;
  /** Legacy preset field mapped to `scale.body`. */
  bodySize?: string;
  /** Legacy preset field mapped to `scale.title`. */
  titleSize?: string;
};

type PresetOverrides = {
  tokens?: Partial<HisHopePresetTokens>;
  typography?: PresetTypographyOverrides;
  layout?: Partial<HisHopeDesignPreset["layout"]>;
  components?: Partial<HisHopeDesignPreset["components"]>;
};

const source = (slug: string): string =>
  `https://getdesign.md/${slug === "linear" ? "linear.app" : slug}/design-md`;

/** Builds a preset from the shared defaults plus per-preset overrides. Internal. */
export const buildHisHopeDesignPreset = (
  id: HisHopeDesignPresetId,
  name: string,
  description: string,
  overrides: PresetOverrides,
): HisHopeDesignPreset => ({
  id,
  name,
  source: source(id),
  description,
  tokens: {
    canvas: "#F6F8F6",
    surface: "#FFFFFF",
    surfaceMuted: "#F0F4F1",
    ink: "#17211C",
    inkMuted: "#5F6D65",
    border: "#DDE6DF",
    primary: "#1F6B4A",
    primaryHover: "#18563B",
    primarySoft: "#E4F1E9",
    focus: "#4C9B70",
    header: "#123B29",
    darkCanvas: "#111815",
    darkSurface: "#18211C",
    darkSurfaceMuted: "#223029",
    darkInk: "#F1F7F2",
    darkInkMuted: "#B8C8BE",
    darkBorder: "#405249",
    darkPrimary: "#66B58A",
    darkPrimaryHover: "#8BC9A5",
    darkPrimarySoft: "#1E4D37",
    darkFocus: "#8BC9A5",
    darkHeader: "#0D2C1F",
    darkOnPrimary: "#FFFFFF",
    ...overrides.tokens,
  },
  typography: (() => {
    const typography = overrides.typography ?? {};
    const {
      bodySize,
      titleSize,
      scale: scaleOverrides,
      body = "HisHope Inter, Inter, ui-sans-serif, system-ui, sans-serif",
      display = "HisHope Inter, Inter, ui-sans-serif, system-ui, sans-serif",
      mono = 'HisHope JetBrains Mono, "Cascadia Mono", Consolas, monospace',
      weight = "400",
      lineHeight = "1.5",
      lineHeightTight = "1.25",
    } = typography;
    return {
      body,
      display,
      mono,
      scale: {
        ...DEFAULT_HIS_HOPE_TYPOGRAPHY_SCALE,
        ...(bodySize ? { body: bodySize } : {}),
        ...(titleSize ? { title: titleSize } : {}),
        ...scaleOverrides,
      },
      weight,
      lineHeight,
      lineHeightTight,
    };
  })(),
  layout: {
    density: "comfortable",
    sidebarWidth: "264px",
    contentMaxWidth: "1200px",
    controlHeight: "40px",
    cardRadius: "8px",
    buttonRadius: "6px",
    inputRadius: "4px",
    ...overrides.layout,
  },
  components: {
    button: "solid",
    table: "quiet",
    navigation: "sidebar",
    ...overrides.components,
  },
});
