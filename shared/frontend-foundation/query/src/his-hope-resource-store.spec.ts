import { Observable, of, throwError } from 'rxjs';
import { HisHopeResourceStore } from './his-hope-resource-store';

describe('HisHopeResourceStore', () => {
  it('loads and reloads data for the current query', () => {
    const store = new HisHopeResourceStore<string, string>((query: string) => of(query.toUpperCase()), 'one');
    store.load();
    expect(store.data()).toBe('ONE');
    store.setQuery('two');
    expect(store.data()).toBe('TWO');
    expect(store.loading()).toBeFalse();
  });

  it('captures loader failures and releases subscriptions on destroy', () => {
    const failure = new Error('failed');
    let unsubscribed = false;
    const source = new Observable<string>(() => () => unsubscribed = true);
    const store = new HisHopeResourceStore<string | undefined, string>(() => throwError(() => failure), undefined);
    store.load();
    expect(store.error()).toBe(failure);
    expect(store.loading()).toBeFalse();
    const inFlightStore = new HisHopeResourceStore<string | undefined, string>(() => source, undefined);
    inFlightStore.load();
    inFlightStore.destroy();
    expect(unsubscribed).toBeTrue();
  });
  it('skips consecutive equal setQuery calls but always fetches on load/reload', () => {
    const calls: Array<{ page: number }> = [];
    const store = new HisHopeResourceStore<{ page: number }, number>((query) => {
      calls.push(query);
      return of(query.page);
    }, { page: 1 });
    store.setQuery({ page: 1 });
    store.setQuery({ page: 1 });
    expect(calls.length).toBe(1);
    store.reload();
    expect(calls.length).toBe(2);
    store.setQuery({ page: 2 });
    store.setQuery({ page: 2 });
    expect(calls.map((query) => query.page)).toEqual([1, 1, 2]);
    expect(store.data()).toBe(2);
  });
});
