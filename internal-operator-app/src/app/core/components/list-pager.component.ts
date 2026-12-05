import { ChangeDetectionStrategy, Component, DestroyRef, Input, inject } from "@angular/core";
import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ServerPagedList } from "../utils/server-paged-list";

/**
 * Search box and pager of a server-paged list (plan 2.5) that is rendered as cards or a plain list.
 * The search goes to the API as `q` (codes, numbers, SKUs and names, depending on the list) and
 * resets to page 1; previous/next move through `page`. Place it above the list:
 * `<op-list-pager [list]="orders" [label]="'customerPortal.productionOrders' | hhTranslate: 'Production orders'" />`
 */
@Component({
  selector: "op-list-pager",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeActionButtonComponent, HisHopeTranslatePipe],
  template: `
    <div class="pager" role="group" [attr.aria-label]="label">
      <label class="search">
        <span class="visually-hidden">{{ "operator.list.search" | hhTranslate: "Search" }}</span>
        <span class="material-icons" aria-hidden="true">search</span>
        <input
          type="search"
          [value]="list.query().search ?? ''"
          [placeholder]="placeholder || ('operator.list.searchPlaceholder' | hhTranslate: 'Search by code, number or name')"
          [attr.aria-label]="('operator.list.search' | hhTranslate: 'Search') + (label ? ': ' + label : '')"
          (input)="onSearchInput($any($event.target).value)"
          (keydown.enter)="flushSearch($any($event.target).value)"
        />
      </label>
      <span class="summary" aria-live="polite">{{ summary() }}</span>
      <div class="nav">
        <hh-action-button kind="secondary" icon="chevron_left" mode="icon-only"
          [label]="'common.previous' | hhTranslate: 'Previous'"
          [disabled]="list.loading() || list.query().page <= 1"
          (pressed)="list.goTo(list.query().page - 1)" />
        <span class="page">{{ list.query().page }} / {{ list.pageCount() }}</span>
        <hh-action-button kind="secondary" icon="chevron_right" mode="icon-only"
          [label]="'common.next' | hhTranslate: 'Next'"
          [disabled]="list.loading() || list.query().page >= list.pageCount()"
          (pressed)="list.goTo(list.query().page + 1)" />
      </div>
    </div>
    @if (list.error()) { <p class="error" role="alert">{{ list.error() }}</p> }
  `,
  styles: [`
    :host { display: block; margin-bottom: var(--space-md); }
    .pager { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-sm) var(--space-md); }
    .search { display: flex; align-items: center; gap: var(--space-2xs); flex: 1 1 240px; max-width: 420px; min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface); color: var(--text-primary); }
    .search:focus-within { outline: 2px solid var(--focus-ring, var(--color-primary)); outline-offset: 1px; }
    .search input { flex: 1; min-width: 0; padding: 0; border: 0; background: transparent; color: inherit; font: inherit; outline: none; }
    .search .material-icons { color: var(--text-secondary); font-size: 20px; }
    .summary, .page { color: var(--text-secondary); font-size: var(--font-size-caption); white-space: nowrap; }
    .nav { display: flex; align-items: center; gap: var(--space-xs, 4px); margin-left: auto; }
    .error { color: var(--color-danger); margin: var(--space-xs, 4px) 0 0; }
    .visually-hidden { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
  `],
})
export class ListPagerComponent {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any -- any row type; the pager only reads paging state.
  @Input({ required: true }) list!: ServerPagedList<any>;
  /** Accessible name of the list, e.g. "Production orders". */
  @Input() label = "";
  /** Placeholder naming what the search matches on this list. */
  @Input() placeholder = "";

  private readonly i18n = inject(HisHopeI18nService);
  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.clearTimer());
  }

  summary(): string {
    this.i18n.locale();
    const total = this.list.total();
    if (!total) return this.list.loading() ? "" : this.i18n.t("operator.list.none", "No records");
    const { page, pageSize } = this.list.query();
    const from = (page - 1) * pageSize + 1;
    const to = Math.min(total, from + Math.max(0, this.list.items().length - 1));
    return this.i18n.t("operator.list.range", "{{from}}–{{to}} of {{total}}", { from: String(from), to: String(to), total: String(total) });
  }

  onSearchInput(value: string): void {
    this.clearTimer();
    this.timer = setTimeout(() => this.flushSearch(value), 350);
  }

  flushSearch(value: string): void {
    this.clearTimer();
    this.list.search(value);
  }

  private clearTimer(): void {
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
  }
}
