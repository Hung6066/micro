import { Component, DestroyRef, OnInit } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { BehaviorSubject, Observable, Subject, of, throwError } from 'rxjs';
import { HisHopeLazyTabs, hisHopeLazyTabs } from './his-hope-lazy-tabs';

type Tab = 'first' | 'second' | 'third';

let calls: Record<Tab, number>;
let tenant$: BehaviorSubject<string>;
let secondResult: () => Observable<unknown>;

@Component({ standalone: true, template: `<p>{{ tabs.active() }}</p>` })
class LazyTabsHostComponent implements OnInit {
  readonly tabs: HisHopeLazyTabs<Tab> = hisHopeLazyTabs<Tab>({
    tabs: ['first', 'second', 'third'],
    resetOn: tenant$,
    loaders: {
      first: () => { calls.first++; },
      second: () => { calls.second++; return secondResult(); },
      third: () => { calls.third++; },
    },
  });
  ngOnInit(): void { this.tabs.start(); }
}

describe('HisHopeLazyTabs', () => {
  beforeEach(() => {
    calls = { first: 0, second: 0, third: 0 };
    tenant$ = new BehaviorSubject('tenant-a');
    secondResult = () => of('ok');
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'page', component: LazyTabsHostComponent }])] });
  });

  async function open(url = '/page') {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl(url, LazyTabsHostComponent);
    return { harness, page, router: TestBed.inject(Router) };
  }

  it('loads only the active tab on start, and every other tab once, when first shown', async () => {
    const { page } = await open();
    expect(calls).toEqual({ first: 1, second: 0, third: 0 });

    page.tabs.select('second');
    page.tabs.select('first');
    page.tabs.select('second');
    expect(calls).toEqual({ first: 1, second: 1, third: 0 });
    expect(page.tabs.isLoaded('second')).toBeTrue();
    expect(page.tabs.isLoaded('third')).toBeFalse();
  });

  it('forgets loaded tabs on a tenant change and reloads only the active tab', async () => {
    const { page } = await open();
    page.tabs.select('second');
    page.tabs.select('third');
    expect(calls).toEqual({ first: 1, second: 1, third: 1 });

    tenant$.next('tenant-b');
    expect(calls).toEqual({ first: 1, second: 1, third: 2 });
    expect(page.tabs.isLoaded('first')).toBeFalse();

    page.tabs.select('first');
    expect(calls.first).toBe(2);
  });

  it('reload() refetches the active tab now, and another tab when it is shown next', async () => {
    const { page } = await open();
    page.tabs.select('second');
    page.tabs.reload();
    expect(calls.second).toBe(2);

    page.tabs.reload('first');
    expect(calls.first).toBe(1);
    page.tabs.select('first');
    expect(calls.first).toBe(2);
  });

  it('tracks an Observable loader as loading, and retries a failed one on the next activation', async () => {
    const pending = new Subject<string>();
    secondResult = () => pending;
    const { page } = await open();
    page.tabs.select('second');
    expect(page.tabs.isLoading('second')).toBeTrue();
    page.tabs.select('first');
    page.tabs.select('second');
    expect(calls.second).toBe(1);
    pending.complete();
    expect(page.tabs.isLoading('second')).toBeFalse();
    expect(page.tabs.isLoaded('second')).toBeTrue();

    secondResult = () => throwError(() => new Error('boom'));
    page.tabs.reload('second');
    expect(calls.second).toBe(2);
    expect(page.tabs.isLoaded('second')).toBeFalse();
    page.tabs.select('first');
    page.tabs.select('second');
    expect(calls.second).toBe(3);
  });

  it('opens the tab named by ?tab= and loads only that tab', async () => {
    const { page } = await open('/page?tab=third');
    expect(page.tabs.active()).toBe('third');
    expect(calls).toEqual({ first: 0, second: 0, third: 1 });
  });

  it('ignores an unknown ?tab= value and select() of an unknown tab', async () => {
    const { page } = await open('/page?tab=nope');
    expect(page.tabs.active()).toBe('first');
    page.tabs.select('nope');
    expect(page.tabs.active()).toBe('first');
    expect(calls).toEqual({ first: 1, second: 0, third: 0 });
  });

  it('writes the selected tab to ?tab= with replaceUrl, keeping other params, and drops it for the default tab', async () => {
    const { harness, page, router } = await open('/page?keep=1');
    const navigate = spyOn(router, 'navigate').and.callThrough();

    page.tabs.select('second');
    await harness.fixture.whenStable();
    expect(navigate).toHaveBeenCalledWith([], jasmine.objectContaining({ queryParams: { tab: 'second' }, queryParamsHandling: 'merge', replaceUrl: true }));
    expect(router.url).toBe('/page?keep=1&tab=second');

    page.tabs.select('first');
    await harness.fixture.whenStable();
    expect(router.url).toBe('/page?keep=1');
  });

  it('follows a ?tab= change in the URL', async () => {
    const { harness, page } = await open();
    await harness.navigateByUrl('/page?tab=second');
    expect(page.tabs.active()).toBe('second');
    expect(calls.second).toBe(1);
  });

  it('works without the router (no URL sync) and loads on start without resetOn', () => {
    const loads: string[] = [];
    const tabs = new HisHopeLazyTabs<'a' | 'b'>({ tabs: ['a', 'b'], loaders: { a: () => { loads.push('a'); }, b: () => { loads.push('b'); } } }, TestBed.inject(DestroyRef));
    tabs.select('b');
    expect(loads).toEqual([]);
    tabs.start();
    expect(loads).toEqual(['b']);
    expect(tabs.tabId('a')).toMatch(/-tab-a$/);
    expect(tabs.panelId('a')).toMatch(/-panel-a$/);
  });
});
