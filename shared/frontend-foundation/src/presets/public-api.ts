/**
 * `@his-hope/frontend-foundation/presets`: the full design preset registry.
 *
 * Every preset definition lives here so it can be loaded on demand.
 * `HisHopeThemeService` applies the default preset synchronously and imports
 * this entry point dynamically only when another preset is selected.
 */
export * from "./design-presets";
