import { DestroyRef, Signal, WritableSignal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { Observable, Subscription, isObservable } from 'rxjs';

/**
 * What `hh-tab-panel` and the `hhTab` buttons need to know about the tabs:
 * the active key and the element ids. `HisHopeTabsComponent` and `HisHopeLazyTabs` both provide it.
 */
export interface HisHopeTabSelection {
  /** Key of the tab shown now (null: none chosen yet). */
  readonly active: Signal<string | null>;
  /** Element id of a tab button. */
  tabId(key: string): string;
  /** Element id of a tab panel. */
  panelId(key: string): string;
  /** True while the tab's data is loading (`aria-busy` on its panel). */
  isLoading?(key: string): boolean;
}

/**
 * Loads one tab's data. Return nothing when the loader starts its own requests, or an Observable
 * that the controller subscribes to: the tab then counts as loading until it completes. Handle
 * errors inside the Observable (`tap({ error })`) to show them; a failed load is not remembered
 * as loaded, so showing the tab again retries it.
 */
export type HisHopeLazyTabLoader = () => Observable<unknown> | void;

export interface HisHopeLazyTabsOptions<T extends string> {
  /** Tab keys in display order. The first one is the default tab. */
  tabs: readonly T[];
  /** What each tab loads the first time it is shown. A tab without a loader needs no data. */
  loaders?: Partial<Record<T, HisHopeLazyTabLoader>>;
  /** Tab shown when the URL names none. Defaults to the first tab. */
  initial?: T;
  /** Query parameter that mirrors the active tab (`?tab=`); `null` turns the sync off. Default `'tab'`. */
  queryParam?: string | null;
  /**
   * Emits when every tab's data is stale, typically the active tenant key. Each emission forgets
   * which tabs are loaded and loads the active one right away (a replaying source also does the first load).
   */
  resetOn?: Observable<unknown>;
  /** Prefix of the tab and panel element ids. Defaults to a unique one. */
  idPrefix?: string;
}

let nextLazyTabsId = 0;

/**
 * Tabs whose data loads on first view. Holds the active tab; runs a tab's loader the first time
 * the tab is shown and remembers it, so switching back does not refetch; `reload(tab)` after a
 * write; `reset()` (or `resetOn`) after a tenant switch reloads only the active tab. Optionally
 * mirrors the active tab in `?tab=` (with `replaceUrl`), so a deep link or refresh opens that tab
 * and loads only it.
 *
 * Create it with `hisHopeLazyTabs()` in a field initializer and call `start()` in `ngOnInit`.
 * Bind it to `<hh-tabs [controller]="tabs">` and `<hh-tab-panel tab="key" [for]="tabs">`.
 */
export class HisHopeLazyTabs<T extends string = string> implements HisHopeTabSelection {
  readonly tabs: readonly T[];
  /** The tab shown now. */
  readonly active: Signal<T>;

  private readonly activeTab: WritableSignal<T>;
  private readonly loadedTabs = signal<ReadonlySet<T>>(new Set());
  private readonly loadingTabs = signal<ReadonlySet<T>>(new Set());
  private readonly inFlight = new Map<T, Subscription>();
  private readonly loaders: Partial<Record<T, HisHopeLazyTabLoader>>;
  private readonly queryParam: string | null;
  private readonly idPrefix: string;
  private started = false;

  constructor(
    private readonly options: HisHopeLazyTabsOptions<T>,
    private readonly destroyRef: DestroyRef,
    private readonly router: Router | null = null,
    private readonly route: ActivatedRoute | null = null,
  ) {
    if (!options.tabs.length) throw new Error('HisHopeLazyTabs needs at least one tab.');
    this.tabs = options.tabs;
    this.loaders = options.loaders ?? {};
    this.queryParam = (options.queryParam === undefined ? 'tab' : options.queryParam) || null;
    this.idPrefix = options.idPrefix ?? `hh-lazy-tabs-${++nextLazyTabsId}`;
    const fromUrl = this.queryParam && route ? this.parse(route.snapshot?.queryParamMap.get(this.queryParam)) : null;
    this.activeTab = signal<T>(fromUrl ?? this.defaultTab);
    this.active = this.activeTab.asReadonly();
    destroyRef.onDestroy(() => this.cancelAll());
  }

  /** True when the tab's data was loaded and not reset since. */
  isLoaded(tab: T): boolean { return this.loadedTabs().has(tab); }
  /** True while an Observable returned by the tab's loader is still running. */
  isLoading(tab: string): boolean { return this.loadingTabs().has(tab as T); }
  isActive(tab: T): boolean { return this.activeTab() === tab; }
  tabId(tab: string): string { return `${this.idPrefix}-tab-${tab}`; }
  panelId(tab: string): string { return `${this.idPrefix}-panel-${tab}`; }
  /** `isLoaded` as a signal, for computed state. */
  loaded(tab: T): Signal<boolean> { return computed(() => this.loadedTabs().has(tab)); }

  /**
   * Loads the active tab (or lets `resetOn` do it on each emission) and follows `?tab=` changes.
   * Call once, from `ngOnInit`, so the loaders run after the component's fields exist.
   */
  start(): void {
    if (this.started) return;
    this.started = true;
    if (this.options.resetOn) {
      this.options.resetOn.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reset());
    } else {
      this.ensureLoaded(this.activeTab());
    }
    const param = this.queryParam;
    if (param && this.route) {
      this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
        const tab = this.parse(params.get(param)) ?? this.defaultTab;
        if (tab !== this.activeTab()) this.show(tab);
      });
    }
  }

  /** Shows a tab, loading its data the first time, and writes it to `?tab=` (replacing the history entry). */
  select(tab: string): void {
    const key = this.parse(tab);
    if (!key) return;
    this.show(key);
    this.writeUrl(key);
  }

  /**
   * Marks a tab's data stale, e.g. after a write. The active tab reloads now; another tab
   * reloads when it is shown next. Without an argument: the active tab.
   */
  reload(tab: T = this.activeTab()): void {
    if (tab === this.activeTab()) {
      if (this.started) this.run(tab);
      return;
    }
    this.cancel(tab);
    this.mark(this.loadedTabs, tab, false);
  }

  /** Forgets every loaded tab (e.g. tenant switch) and loads the active one again. */
  reset(): void {
    this.cancelAll();
    this.loadedTabs.set(new Set());
    this.loadingTabs.set(new Set());
    if (this.started) this.run(this.activeTab());
  }

  private get defaultTab(): T {
    const initial = this.options.initial;
    return initial && this.tabs.includes(initial) ? initial : this.tabs[0];
  }

  private parse(value: string | null | undefined): T | null {
    return value && (this.tabs as readonly string[]).includes(value) ? (value as T) : null;
  }

  private show(tab: T): void {
    this.activeTab.set(tab);
    if (this.started) this.ensureLoaded(tab);
  }

  private ensureLoaded(tab: T): void {
    if (this.loadedTabs().has(tab) || this.inFlight.has(tab)) return;
    this.run(tab);
  }

  private run(tab: T): void {
    this.cancel(tab);
    this.mark(this.loadedTabs, tab, true);
    const result = this.loaders[tab]?.();
    if (!isObservable(result)) return;
    this.mark(this.loadingTabs, tab, true);
    const subscription = result.subscribe({
      error: () => {
        this.inFlight.delete(tab);
        this.mark(this.loadingTabs, tab, false);
        this.mark(this.loadedTabs, tab, false);
      },
      complete: () => {
        this.inFlight.delete(tab);
        this.mark(this.loadingTabs, tab, false);
      },
    });
    if (!subscription.closed) this.inFlight.set(tab, subscription);
  }

  private cancel(tab: T): void {
    this.inFlight.get(tab)?.unsubscribe();
    this.inFlight.delete(tab);
    this.mark(this.loadingTabs, tab, false);
  }

  private cancelAll(): void {
    for (const subscription of this.inFlight.values()) subscription.unsubscribe();
    this.inFlight.clear();
  }

  private mark(set: WritableSignal<ReadonlySet<T>>, tab: T, present: boolean): void {
    if (set().has(tab) === present) return;
    const next = new Set(set());
    if (present) next.add(tab); else next.delete(tab);
    set.set(next);
  }

  private writeUrl(tab: T): void {
    const param = this.queryParam;
    if (!param || !this.router || !this.route) return;
    const value = tab === this.defaultTab ? null : tab;
    if ((this.route.snapshot?.queryParamMap.get(param) ?? null) === value) return;
    void this.router.navigate([], { relativeTo: this.route, queryParams: { [param]: value }, queryParamsHandling: 'merge', replaceUrl: true });
  }
}

/**
 * Creates a `HisHopeLazyTabs` in an injection context (a field initializer): it takes the
 * component's DestroyRef and, when the router is provided, the current route for `?tab=`.
 */
export function hisHopeLazyTabs<T extends string>(options: HisHopeLazyTabsOptions<T>): HisHopeLazyTabs<T> {
  return new HisHopeLazyTabs<T>(options, inject(DestroyRef), inject(Router, { optional: true }), inject(ActivatedRoute, { optional: true }));
}
