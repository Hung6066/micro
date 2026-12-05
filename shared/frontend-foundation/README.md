# His.Hope Frontend Foundation

The shared frontend foundation is the visual and interaction seam for the three Angular applications.

The project-wide visual contract lives in [`DESIGN.md`](../../DESIGN.md). Read it before adding a new screen or component; this package implements its tokens and primitives.

## What belongs here

- `src/styles/_tokens.scss`: colors, typography, spacing, radii and layout variables.
- `src/styles/_material-theme.scss`: the single Angular Material theme.
- `src/styles/_foundation.scss`: reset, component states, tables, forms and responsive utilities.
- `ui/<group>/src/`: standalone UI primitives, published as the `ui/*` entry points listed below.
- `src/auth/` and `src/http/`: shared cross-app behavior and response normalization.
- `src/security/`: browser passkey support detection/registration/assertion and
  provider-neutral security contracts used by Angular applications.

## Entry points

Import from the narrowest entry point that has what you need. Each one is its own
module in the published package, so an application bundler puts its code only in
the chunks that use it: a lazy route that renders a data table pulls in
`ui/data-table`, and the app shell does not.

| Entry point | Contents |
| --- | --- |
| `@his-hope/frontend-foundation` | HTTP interceptors, error handling, `HisHopeThemeService`, runtime config, security helpers, token contracts |
| `@his-hope/frontend-foundation/ui/shell` | App shell, brand, command palette, offline banner, toasts, page layout and headers, toolbars, buttons, state, status badge, menu, tooltip, navigation, tabs and lazy tabs, workflow stepper |
| `@his-hope/frontend-foundation/ui/data-table` | `hh-data-table` and its cell/detail directives, query helpers, table editor, table shell/state, resource list page |
| `@his-hope/frontend-foundation/ui/select` | Select, multi-select, chips, date range |
| `@his-hope/frontend-foundation/ui/forms` | Form field, form layout and section, validation summary, focus/validation helpers, file upload |
| `@his-hope/frontend-foundation/ui/dialogs` | `HisHopeDialogService`, confirm dialog, create dialog shell, entity dialog, session timeout dialog |
| `@his-hope/frontend-foundation/ui/mobile` | Mobile primitives, mobile resource list and entity edit pages, schema form, config navigation, device/session screens |
| `@his-hope/frontend-foundation/ui` | Compatibility barrel that re-exports all `ui/*` entry points |
| `@his-hope/frontend-foundation/presets` | The full design preset registry, loaded on demand by `HisHopeThemeService` |
| `@his-hope/frontend-foundation/auth`, `/i18n`, `/forms`, `/query`, `/domain`, `/contracts` | Permissions, translation, form renderer, resource state, domain widgets, shared contracts |

The `ui` barrel keeps older imports compiling and still splits correctly (the
package is `"sideEffects": false`), but new code should name the specific entry
point so it is clear which chunk a page pulls in.

## Create a new page

Feature pages should own only domain data and actions. Compose the shared primitives:

```html
<hh-page-header
  title="Patients"
  subtitle="Manage the hospital patient registry"
>
  <button mat-flat-button color="primary" (click)="create()">
    <span class="material-icons">add</span>
    New patient
  </button>
</hh-page-header>

<mat-card>
  @if (loading) {
  <hh-state kind="loading" message="Loading patients..." />
  } @else if (error) {
  <hh-state kind="error" icon="error" [message]="error">
    <button mat-stroked-button (click)="reload()">Retry</button>
  </hh-state>
  } @else if (patients.length === 0) {
  <hh-state icon="person_search" message="No patients found." />
  } @else {
  <!-- Domain-specific table only. Shared table styling is global. -->
  }
</mat-card>
```

Use composition for UI. Use inheritance only for genuinely shared behavior, such as a small `LoadablePage` state model. Do not create a base component for markup or CSS.

## Rules

1. New UI gets tokens and shared primitives first; feature CSS is for domain layout only.
2. No app-specific Material palette, font stack or button reset.
3. Every data page has loading, error, empty and mobile states.
4. Use standalone imports from `@his-hope/frontend-foundation` and its entry points. Lazy routes import tables from `ui/data-table`; the app shell imports only `ui/shell`.
5. Keep the foundation dependency-light: primitives use native HTML and CSS where Material is not needed.

The shared UX primitives include `hh-filter-toolbar`, `hh-skeleton` and `hh-confirm-dialog`. Prefer these over browser alerts, ad-hoc loading text and page-specific filter wrappers.

For complete integration examples, API contracts, accessibility rules, theme/i18n setup, DataTable adapters, and CI commands, read [`docs/INTEGRATION.md`](./docs/INTEGRATION.md).

### Enterprise interaction contracts

- `hh-confirm-dialog` is an accessible destructive-action dialog with Escape handling, focus trapping and focus restoration.
- `HisHopeDialogService` opens any standalone component in a CDK-overlay modal with focus trap, focus restoration and Escape/backdrop close; inject `HisHopeDialogRef`/`HIS_HOPE_DIALOG_DATA` inside the opened component. Prefer this over `MatDialog` for new dialogs.
- `hh-menu`/`[hhMenuTriggerFor]` and `[hhTooltip]` are CDK-overlay-backed dropdown menu and hover/focus tooltip primitives.
- `hh-select` is a `ControlValueAccessor` combobox (`role="listbox"` overlay panel, keyboard nav) for use inside `hh-form-field`.
- `hh-multi-select` is the multi-value counterpart of `hh-select` (checkbox-style options, panel stays open across selections, `aria-multiselectable`).
- `hh-chips` is a free-form tag/chip input (`ControlValueAccessor` over `string[]`, Enter/comma to add, Backspace to remove the last chip).
- `hh-date-range` is a two-field native date range picker (`ControlValueAccessor` over `{ start, end }`) with cross-field min/max wiring and an inline validation message when the end date precedes the start date.
- `hh-file-upload` is a drag-and-drop/click-to-browse file picker with client-side mime/size validation; rejected files are never added and are surfaced via a `rejected` output.
- `[hhPhiMask]` masks sensitive text by default and reveals it only on click/keyboard activation, auto re-masking after a configurable timeout. Display-layer only — pair with real authorization checks for genuinely restricted data.
- `hh-session-timeout-dialog` is a presentational countdown dialog for idle/session-expiry warnings; the host app owns idle detection and opens it via `HisHopeDialogService`.
- `*hhHasPermission` (from `@his-hope/frontend-foundation/auth`) is a structural directive that reactively shows/hides content based on `HisHopePermissionService`.
- `hh-data-table` supports loading/error/empty states and, in configured data mode, sorting, pagination, row selection, column visibility, bulk actions and manual-scroll virtualization.
- `hh-filter-toolbar` supports a debounced search field and a clear action while still accepting projected filters.
- `hh-form-field` standardizes labels, required markers, hints, validation errors and dirty/disabled states. Feature controls should bind `aria-describedby` to the field's hint/error id.
- `hh-toast-outlet` and `HisHopeToastService` provide consistent transient notifications.
- `hh-drawer`, `hh-popover`, `hh-tabs`, `hh-breadcrumb` and `hh-permission-button` provide shared shell/action contracts for feature modules.
- `hh-tabs` drives selection itself (`[(activeTab)]`, `hhTab="key"` buttons with ids, `aria-controls` and roving `tabindex`). `hh-tab-panel` renders a tab's `<ng-template hhTabPanelContent>` only while it is active (`keepAlive` keeps a visited one). `HisHopeLazyTabs` (`hisHopeLazyTabs()`) loads each tab's data on first view, reloads only the active tab on `resetOn` (tenant switch) and can mirror the tab in `?tab=`. See [docs/USAGE.md](./docs/USAGE.md#lazy-tabs).

The package is versioned in `shared/frontend-foundation/package.json` and follows the API rules in [`COMPATIBILITY.md`](./COMPATIBILITY.md). Applications currently consume the workspace package source for local development; release builds must run `npm run release:check` before publishing the restricted package.

## OIDC and security boundary

This package is a client-side seam, not an identity provider and not an
authorization decision point. Angular applications use the shared auth
coordinator/interceptors for OIDC Authorization Code + PKCE, while the
Identity Service remains authoritative for tokens, sessions, MFA, roles and
permissions.

The exported security contracts are intentionally provider-neutral:

- `HisHopeBrowserPasskeyClient` wraps WebAuthn capability detection,
  registration and authentication. The application supplies the server's
  creation/request options and sends the resulting credential response back to
  the Identity Service.
- `HisHopePasskeyClient` and the provider contracts describe passkey, MFA,
  LDAP/AD and SAML operations without coupling the foundation to a domain page.
- SAML/LDAP are login mechanisms at the Identity Service boundary; Angular
  receives the resulting OIDC session/code flow and must not process a
  federation-specific assertion or token.

Feature pages must not call `navigator.credentials`, provider URLs, or token
endpoints directly. Keep those calls in an application adapter and compose the
shared loading, error, retry and forbidden states for the UI.

## Mobile component set

The mobile components are standalone, Ionic-inspired primitives with His.Hope tokens and no Ionic runtime dependency:

- `hh-mobile-infinite-list`: feed semantics, load-more action, end state and loading skeleton.
- `hh-mobile-refresher`: touch pull-to-refresh contract for native and mobile web shells.
- `hh-mobile-searchbar`: 250ms debounced search, clear action and accessible label.
- `hh-mobile-action-sheet`: bottom action menu with backdrop and Escape dismissal.
- `hh-mobile-bottom-sheet`: detail/filter surface with safe-area padding and Escape dismissal.
- `hh-mobile-segment`: accessible tab-like view switcher.
- `hh-mobile-accordion`: compact expandable information section.
- `hh-mobile-avatar`: image or initials avatar with accessible name.
- `hh-mobile-date-time`: native date or datetime-local control with shared field styling.
- `hh-mobile-otp`: numeric MFA/verification code input with auto-advance and paste handling.

Import them from `@his-hope/frontend-foundation`. Sensitive healthcare actions belong in the action sheet or detail surface and must not use swipe-to-delete.

## Enterprise interaction primitives

- `hh-confirm-dialog` provides `alertdialog` semantics, labelled description, focus trapping, Escape-to-cancel and focus restoration.
- `hh-data-table` owns loading, error, empty and compact-density states while feature pages project the domain table.
- `hh-form-field` owns label, required marker, hint and validation error presentation.
- `hh-toast-outlet` renders notifications from `HisHopeToastService`; call `toast.success(...)`, `toast.error(...)` or the other semantic methods from feature services.

Example:

```html
<hh-form-field
  controlId="email"
  label="Email"
  [required]
  error="Email is required"
>
  <input id="email" type="email" />
</hh-form-field>

<hh-data-table
  [loading]="loading"
  [empty]="!rows.length"
  [error]="error"
  (retry)="reload()"
>
  <table mat-table [dataSource]="rows"></table>
</hh-data-table>
```
