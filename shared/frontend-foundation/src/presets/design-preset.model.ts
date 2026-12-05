import type { HisHopeTypographyScale } from "@his-hope/frontend-foundation/contracts";

export type HisHopeDesignPresetId =
  | "linear"
  | "intercom"
  | "supabase"
  | "hashicorp"
  | "stripe"
  | "notion"
  | "airtable"
  | "apple"
  | "cal"
  | "claude"
  | "coinbase"
  | "cursor"
  | "figma"
  | "ibm"
  | "mintlify"
  | "raycast"
  | "sentry"
  | "spotify"
  | "vercel"
  | "wise";

export interface HisHopePresetTokens {
  readonly canvas: string;
  readonly surface: string;
  readonly surfaceMuted: string;
  readonly ink: string;
  readonly inkMuted: string;
  readonly border: string;
  readonly primary: string;
  readonly primaryHover: string;
  readonly primarySoft: string;
  readonly focus: string;
  readonly header: string;
  readonly darkCanvas: string;
  readonly darkSurface: string;
  readonly darkSurfaceMuted: string;
  readonly darkInk: string;
  readonly darkInkMuted: string;
  readonly darkBorder: string;
  readonly darkPrimary: string;
  readonly darkPrimaryHover: string;
  readonly darkPrimarySoft: string;
  readonly darkFocus: string;
  readonly darkHeader: string;
  readonly darkOnPrimary: string;
}

export interface HisHopeDesignPreset {
  readonly id: HisHopeDesignPresetId;
  readonly name: string;
  readonly source: string;
  readonly description: string;
  readonly tokens: HisHopePresetTokens;
  readonly typography: Readonly<{
    body: string;
    display: string;
    mono: string;
    scale: HisHopeTypographyScale;
    weight: string;
    lineHeight: string;
    lineHeightTight: string;
  }>;
  readonly layout: Readonly<{
    density: "compact" | "comfortable" | "spacious";
    sidebarWidth: string;
    contentMaxWidth: string;
    controlHeight: string;
    cardRadius: string;
    buttonRadius: string;
    inputRadius: string;
  }>;
  readonly components: Readonly<{
    button: "solid" | "soft" | "outline" | "pill";
    table: "dense" | "quiet" | "colorful" | "editorial";
    navigation: "rail" | "sidebar" | "workspace" | "command";
  }>;
}
