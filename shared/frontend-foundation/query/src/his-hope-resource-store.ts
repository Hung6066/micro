import { DestroyRef, signal } from '@angular/core';
import { Observable, Subject, Subscription, switchMap, tap, catchError, EMPTY, finalize, distinctUntilChanged, merge } from 'rxjs';

export type HisHopeResourceLoader<TQuery, TData> = (query: TQuery) => Observable<TData>;

export interface HisHopeResourceDefinition<TQuery, TData> {
  key: string;
  initialQuery: TQuery;
  load: HisHopeResourceLoader<TQuery, TData>;
}

/** Default query equality for `setQuery`: same reference or same JSON. */
export function hisHopeSameResourceQuery<TQuery>(previous: TQuery, next: TQuery): boolean {
  if (Object.is(previous, next)) return true;
  if (typeof previous !== 'object' || typeof next !== 'object' || !previous || !next) return false;
  try {
    return JSON.stringify(previous) === JSON.stringify(next);
  } catch {
    return false;
  }
}

export class HisHopeResourceStore<TQuery, TData> {
  readonly query = signal<TQuery>(undefined as TQuery);
  readonly data = signal<TData | null>(null);
  readonly loading = signal(false);
  readonly error = signal<unknown | null>(null);
  /** setQuery() requests; consecutive equal queries are dropped. */
  private readonly querySubject = new Subject<TQuery>();
  /** load()/reload() requests; always fetch. */
  private readonly loadSubject = new Subject<TQuery>();
  private readonly subscription: Subscription;
  private requestId = 0;

  constructor(
    private readonly loader: HisHopeResourceLoader<TQuery, TData>,
    initialQuery: TQuery,
    destroyRef?: DestroyRef,
    queryEqual: (previous: TQuery, next: TQuery) => boolean = hisHopeSameResourceQuery,
  ) {
    this.query.set(initialQuery);
    this.subscription = merge(
      this.querySubject.pipe(distinctUntilChanged(queryEqual)),
      this.loadSubject,
    ).pipe(
      tap(() => { this.requestId += 1; this.loading.set(true); this.error.set(null); }),
      switchMap(query => {
        const requestId = this.requestId;
        return this.loader(query).pipe(
          tap(value => this.data.set(value)),
          catchError(error => { if (requestId === this.requestId) this.error.set(error); return EMPTY; }),
          finalize(() => { if (requestId === this.requestId) this.loading.set(false); }),
        );
      }),
    ).subscribe();
    destroyRef?.onDestroy(() => this.destroy());
  }

  setQuery(query: TQuery): void { this.query.set(query); this.querySubject.next(query); }
  load(): void { this.loadSubject.next(this.query()); }
  reload(): void { this.load(); }
  destroy(): void { this.subscription.unsubscribe(); }
}