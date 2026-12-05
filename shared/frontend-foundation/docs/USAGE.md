# Shared Foundation Usage

The foundation is the product UI contract for His.Hope applications. Feature code owns domain data and routing; the foundation owns layout, states, controls, accessibility semantics, and tokens.

## Do

- Use `hh-page-layout`, `hh-page-header`, `hh-filter-toolbar`, `hh-data-table`, and `hh-state` for page structure.
- Pass stable `id` or `key` values to table rows.
- Use tokens from `_tokens.scss` for color, typography, spacing, and control dimensions.
- Keep destructive actions behind confirmation and emit audit feedback after the server result is known.
- Provide a loading, empty, error, and unavailable state for every remote workflow.

## Do not

- Add feature-level hex colors or arbitrary font sizes.
- Rebuild tables, buttons, badges, drawers, or dialogs inside a feature page.
- Treat a successful build as accessibility evidence. Run the Storybook a11y gate and keyboard checks.
- Hide a permission-denied action without an explicit product decision. Prefer a disabled action with an explanation when discoverability matters.

## Imports and bundle size

Import UI from the specific entry point: `@his-hope/frontend-foundation/ui/shell`, `ui/data-table`, `ui/select`, `ui/forms`, `ui/dialogs` or `ui/mobile`. The app shell (`app.component.ts`, guards, interceptors and anything else in the initial bundle) should import only `ui/shell`. A feature that needs `hh-data-table` must be a lazy route (`loadComponent` / `loadChildren`) importing `ui/data-table`, so the table code downloads with that route and not at startup.

`@his-hope/frontend-foundation/ui` still re-exports everything for compatibility. It splits correctly too, because the package is `"sideEffects": false`, but the specific entry point documents intent and keeps a stray shell import from pulling a whole group in.

Design presets follow the same rule: `HisHopeThemeService` applies the default preset synchronously at startup and loads the full registry (`@his-hope/frontend-foundation/presets`) only when another preset is selected.

## DataTable contract

Use `mode="server"` with `totalItems`, `pageChange`, `pageSizeChange`, and `sortChange`. The application owns the HTTP request and replaces `rows`; the component never silently performs a second request. Inline editors support text, number, date, select, and autocomplete. Use `editValidator` for synchronous field validation and `savingRowKey` while the save request is pending.

`exportRequested`, `bulkActionRequested`, and `rowEditUndo` are explicit domain events. The consuming application must implement authorization, persistence, audit logging, and undo policy.

## Lazy tabs

A tabbed page shows its tab bar and the active tab at once and loads the other tabs only when they are opened. Do not render every panel and hide the inactive ones: hidden panels still build their DOM, run their bindings and fetch their data.

```ts
readonly tabs = hisHopeLazyTabs<"orders" | "suppliers">({
  tabs: ["orders", "suppliers"],                 // the first one is the default tab
  resetOn: this.tenant.activeTenantKey$,          // each emission forgets loaded tabs and reloads the active one
  loaders: {
    orders: () => this.orderList.load(),          // void: the loader runs its own requests
    suppliers: () => forkJoin([a$, b$]).pipe(tap(...)), // Observable: tracked by tabs.isLoading("suppliers")
  },
});
ngOnInit(): void { this.tabs.start(); }          // loads the active tab after the fields exist
```

```html
<hh-tabs [label]="'Sections'" [controller]="tabs">
  <button hhTab="orders">Orders</button><button hhTab="suppliers">Suppliers</button>
</hh-tabs>
<hh-tab-panel tab="orders" [for]="tabs">
  <ng-template hhTabPanelContent>@if (tabs.isLoading("orders")) { <hh-state kind="loading" /> } @else { … }</ng-template>
</hh-tab-panel>
```

- A loader runs once, the first time its tab is shown; switching back keeps the data. A failed Observable is not remembered as loaded, so showing the tab again retries it. Handle the error inside the Observable to display it.
- After a write call `tabs.reload("orders")`: the active tab reloads now, another tab is marked stale and reloads when it is shown next.
- The active tab is mirrored in `?tab=` (with `replaceUrl`, default tab omitted) when the router is provided, so a deep link or refresh opens and loads only that tab. Pass `queryParam: null` to turn this off, or another name for a second tab group on the page.
- Without a controller, `<hh-tabs #t [(activeTab)]="key">` with `hhTab` buttons and `<hh-tab-panel [for]="t">` gives the same lazy rendering for tabs that need no data.
- `hh-tabs` moves focus with the arrow, Home and End keys (manual activation: Enter or Space opens the focused tab, so arrowing through tabs does not load them).
