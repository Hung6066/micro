# Changelog

## Unreleased

- **Bundle size (additive):** the `ui` entry point is split into `ui/shell`, `ui/data-table`, `ui/select`, `ui/forms`, `ui/dialogs` and `ui/mobile`, each its own FESM module, so an app's initial chunk only carries the UI groups its shell uses (the data table now loads with the lazy routes that render it). `@his-hope/frontend-foundation/ui` stays as a barrel re-exporting all six, with the same 97 exports, so existing imports keep compiling. The package now declares `"sideEffects": false`. The full design preset registry moved to the new `@his-hope/frontend-foundation/presets` entry point and `HisHopeThemeService` loads it on demand; only the default preset is in the initial bundle and it is still applied synchronously at startup. `setPreset` now returns a promise (settles when the preset is applied) and `loadPresets()` was added; `hh-preset-switcher` lists presets once the registry has loaded. The last non-default preset is cached in `localStorage` (`hh-ui-preset-definition`) so a reload applies it before the registry arrives. `HIS_HOPE_DESIGN_PRESETS` and `getHisHopeDesignPreset` remain exported from the root entry point.
- **Breaking (i18n):** the foundation dictionaries are no longer in the initial bundle. They are split per locale into namespace groups (`core`, `admin`, `customerPortal`, `mobile`, `clinical`), each a lazy chunk, and only the active locale's groups are downloaded. `hisHopeEn` and `hisHopeViVN` are removed from `@his-hope/frontend-foundation/i18n`. New: `provideHisHopeI18n({ namespaces, translations, localeAliases })` (app initializer waits for the active locale), `HisHopeI18nService.ready()` / `loadLocale()` / `isLocaleAvailable()`, `preloadHisHopeDictionaries()` for unit tests. `setLocale` now returns a promise and switches once the dictionary has loaded. App translations passed to `provideHisHopeI18n` rank between server translations and the foundation dictionary.
- Added lazy tabs: `hh-tabs` gains `[(activeTab)]` and `[controller]`, the `hhTab` button directive (ids, `aria-controls`, roving `tabindex`), `hh-tab-panel` with `<ng-template hhTabPanelContent>` (rendered only while active, optional `keepAlive`), and the `HisHopeLazyTabs` controller / `hisHopeLazyTabs()` (per-tab loaders run on first view, `reload(tab)`, `resetOn`, `?tab=` sync with `replaceUrl`). Additive; existing `hh-tabs` usage is unchanged.
- Added ten Ionic-inspired mobile primitives for list loading, refresh, search, sheets, segments, accordion, avatar, date/time and OTP flows.
- Added centralized `HisHopePermissionService` for permission-aware controls.
- Added vendor-neutral `HisHopePerformanceTelemetryService` for frontend performance metrics.
- Added design-token lint enforcement to the foundation CI gates.
- Wired preset `components.button/table/navigation` variants to `data-ui-*` attributes and generic `_presets.scss` rules, so every registry preset drives a full button/table/navigation look, not just color tokens. Added `<hh-preset-switcher />` to swap the active design system at runtime.

## 1.1.0 - 2026-07-25

- Published an Angular package artifact through ng-packagr with public Sass and type entrypoints.
- Added cross-tab locale/theme synchronization and dark/high-contrast token coverage.
- Added cursor pagination, virtualized table windows, bulk-job status and inline conflict resolution contracts.
- Added multi-column sort, URL query synchronization, unified debounced query service, keyboard column reorder, CVA table editors, row retry/undo events, and async export-job contracts.

## 1.0.0 - 2026-07-25

- First versioned release of the His.Hope frontend foundation.
- Shared page layout, navigation, state, status, form, table and notification contracts.
- DataTable sorting, pagination, selection, column visibility and optional inline editing.
- DataTable bulk/export events emit stable row keys instead of full row payloads to reduce sensitive-data exposure.
- Auth coordinator validates same-origin return URLs and reduces background session polling when the tab is hidden.
- Accessibility contracts for dialogs, status messages and keyboard-visible controls.

Release policy: breaking public API changes require a major version; additive inputs/outputs are minor releases; styling fixes and documentation are patch releases.
