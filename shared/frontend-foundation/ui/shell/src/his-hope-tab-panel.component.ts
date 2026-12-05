import { ChangeDetectionStrategy, Component, Directive, TemplateRef, computed, contentChild, inject, input, linkedSignal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { HisHopeTabsComponent } from './his-hope-navigation.component';
import { HisHopeTabSelection } from './his-hope-lazy-tabs';

/**
 * A tab button inside `<hh-tabs>`: `<button hhTab="products">Products</button>`.
 * Sets the role, ids, `aria-selected`, `aria-controls`, roving `tabindex` and the active style,
 * and selects the tab on click. `hh-tabs` already moves focus with the arrow, Home and End keys.
 */
@Directive({
  selector: 'button[hhTab]',
  standalone: true,
  host: {
    role: 'tab',
    type: 'button',
    '[id]': 'tabs.tabId(hhTab())',
    '[attr.aria-selected]': 'selected()',
    '[attr.aria-controls]': 'tabs.panelId(hhTab())',
    '[attr.tabindex]': 'selected() ? 0 : -1',
    '[class.active]': 'selected()',
    '(click)': 'tabs.select(hhTab())',
  },
})
export class HisHopeTabDirective {
  protected readonly tabs = inject(HisHopeTabsComponent);
  readonly hhTab = input.required<string>();
  protected readonly selected = computed(() => this.tabs.active() === this.hhTab());
}

/** The lazily rendered body of an `hh-tab-panel`: `<ng-template hhTabPanelContent>…</ng-template>`. */
@Directive({ selector: 'ng-template[hhTabPanelContent]', standalone: true })
export class HisHopeTabPanelContentDirective {
  readonly template = inject<TemplateRef<unknown>>(TemplateRef);
}

/**
 * The panel of one tab. Its body (an `<ng-template hhTabPanelContent>`) is created only when the
 * tab is active, so a hidden tab builds no DOM and runs no bindings:
 *
 * ```html
 * <hh-tab-panel tab="products" [for]="tabs">
 *   <ng-template hhTabPanelContent>…</ng-template>
 * </hh-tab-panel>
 * ```
 *
 * `for` is the `hh-tabs` component (`#t="hhTabs"`) or the `HisHopeLazyTabs` controller.
 * By default the body is destroyed when another tab is shown; `keepAlive` keeps a visited
 * body (and its form state) and only hides it.
 */
@Component({
  selector: 'hh-tab-panel',
  standalone: true,
  imports: [NgTemplateOutlet],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    role: 'tabpanel',
    tabindex: '0',
    '[id]': 'for().panelId(tab())',
    '[attr.aria-labelledby]': 'for().tabId(tab())',
    '[attr.aria-busy]': 'busy() ? "true" : null',
    '[hidden]': '!active()',
  },
  template: `@if (rendered() && content(); as body) { <ng-container [ngTemplateOutlet]="body.template" /> }`,
  styles: [`:host { display: block; } :host([hidden]) { display: none; } :host(:focus-visible) { outline: var(--focus-ring-width) solid var(--color-focus); outline-offset: var(--focus-ring-offset); }`],
})
export class HisHopeTabPanelComponent {
  readonly tab = input.required<string>();
  readonly for = input.required<HisHopeTabSelection>();
  /** Keep the body after it was shown once, instead of destroying it when another tab is shown. */
  readonly keepAlive = input(false);
  protected readonly content = contentChild(HisHopeTabPanelContentDirective);
  readonly active = computed(() => this.for().active() === this.tab());
  protected readonly busy = computed(() => this.for().isLoading?.(this.tab()) ?? false);
  private readonly visited = linkedSignal<{ active: boolean; tab: string; for: HisHopeTabSelection }, boolean>({
    source: () => ({ active: this.active(), tab: this.tab(), for: this.for() }),
    computation: (next, previous) => next.active || (!!previous?.value && previous.source.tab === next.tab && previous.source.for === next.for),
  });
  /** True when the body exists: while active, or once visited with `keepAlive`. */
  readonly rendered = computed(() => { const visited = this.visited(); return this.active() || (this.keepAlive() && visited); });
}

/** `hhTab`, `hh-tab-panel` and its content directive, for a component's `imports` (next to `HisHopeTabsComponent`). */
export const HIS_HOPE_TAB_PANEL_IMPORTS = [HisHopeTabDirective, HisHopeTabPanelComponent, HisHopeTabPanelContentDirective] as const;
