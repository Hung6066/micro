import { DestroyRef, signal } from "@angular/core";
import { Observable, Subscription } from "rxjs";
import type { HisHopePageQuery } from "@his-hope/frontend-foundation/contracts";

/** Default rows per page of the operator's server-paged lists (the API's own default). */
export const MANUFACTURING_PAGE_SIZE = 50;

/** What a paged ManufacturingService list is asked for: `page`, `pageSize` and the `q` search. */
export interface ManufacturingPageRequest {
  page: number;
  pageSize: number;
  q?: string;
}

/** Body of a paged ManufacturingService list (`PagedResult`; the extra paging flags are not needed here). */
export interface ManufacturingPage<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/**
 * Plan 2.5: a list endpoint answers `PagedResult` when asked with `page`, but a ManufacturingService
 * deployed before paging still answers with the legacy plain array. Both become one page here
 * (the array counts as everything there is), so the UI works against either version.
 */
export function toManufacturingPage<T>(
  result: ManufacturingPage<T> | T[] | null | undefined,
  request: ManufacturingPageRequest,
): ManufacturingPage<T> {
  if (Array.isArray(result)) return { items: result, totalCount: result.length, page: 1, pageSize: Math.max(request.pageSize, result.length) };
  const items = Array.isArray(result?.items) ? result.items : [];
  return {
    items,
    totalCount: typeof result?.totalCount === "number" ? result.totalCount : items.length,
    page: typeof result?.page === "number" ? result.page : request.page,
    pageSize: typeof result?.pageSize === "number" ? result.pageSize : request.pageSize,
  };
}

/** The API request for a table query: page from 1, default page size, trimmed search or none. */
export function toPageRequest(query: HisHopePageQuery, defaultPageSize = MANUFACTURING_PAGE_SIZE): ManufacturingPageRequest {
  const q = query.search?.trim();
  return {
    page: Math.max(1, Math.trunc(query.page || 1)),
    pageSize: query.pageSize > 0 ? query.pageSize : defaultPageSize,
    ...(q ? { q } : {}),
  };
}

export interface ServerPagedListOptions<T> {
  /** Unsubscribes the in-flight request when the page is destroyed. */
  destroyRef: DestroyRef;
  /** Localized message for a failed load. */
  errorMessage: (error: unknown) => string;
  pageSize?: number;
  /** Called with the rows of each loaded page (e.g. to fetch per-row extras). */
  onLoaded?: (items: T[]) => void;
}

/**
 * State of one server-paged list (plan 2.5) for pages that render cards or tables themselves:
 * the current query (page, page size, `q`), the rows of that page, the total and the load state.
 * Signals, so OnPush templates update without `markForCheck`. A new load cancels the one in
 * flight, so a slow earlier page can never replace a later one. `<op-list-pager>` drives it.
 */
export class ServerPagedList<T extends { id: string }> {
  readonly items = signal<T[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly error = signal("");
  readonly query = signal<HisHopePageQuery>({ page: 1, pageSize: MANUFACTURING_PAGE_SIZE });

  private subscription: Subscription | null = null;

  constructor(
    private readonly fetch: (request: ManufacturingPageRequest) => Observable<ManufacturingPage<T> | T[]>,
    private readonly options: ServerPagedListOptions<T>,
  ) {
    if (options.pageSize) this.query.set({ page: 1, pageSize: options.pageSize });
    options.destroyRef.onDestroy(() => this.subscription?.unsubscribe());
  }

  /** (Re)loads the current page, e.g. after an action or a tenant switch. */
  load(): void {
    this.subscription?.unsubscribe();
    const request = toPageRequest(this.query(), this.options.pageSize);
    this.loading.set(true);
    this.error.set("");
    this.subscription = this.fetch(request).subscribe({
      next: (result) => {
        const page = toManufacturingPage(result, request);
        this.items.set(page.items);
        this.total.set(page.totalCount);
        this.loading.set(false);
        this.loaded.set(true);
        this.options.onLoaded?.(page.items);
      },
      error: (error: unknown) => {
        this.error.set(this.options.errorMessage(error));
        this.loading.set(false);
        this.loaded.set(true);
      },
    });
  }

  /** Applies a table query (page, size, search) and loads it. */
  setQuery(query: HisHopePageQuery): void {
    this.query.set({ ...query, pageSize: query.pageSize > 0 ? query.pageSize : this.options.pageSize ?? MANUFACTURING_PAGE_SIZE });
    this.load();
  }

  /** New search text: back to page 1. */
  search(text: string): void {
    const search = text.trim() || undefined;
    if (search === (this.query().search?.trim() || undefined)) return;
    this.setQuery({ ...this.query(), page: 1, search });
  }

  /** Filters changed outside the query (status, lot ...): back to page 1. */
  reset(): void {
    this.setQuery({ ...this.query(), page: 1 });
  }

  goTo(page: number): void {
    const last = this.pageCount();
    const target = Math.min(Math.max(1, page), last);
    if (target === this.query().page) return;
    this.setQuery({ ...this.query(), page: target });
  }

  pageCount(): number {
    return Math.max(1, Math.ceil(this.total() / Math.max(1, this.query().pageSize)));
  }

  /** Puts the record a write returned in place of the old one (keeps the new rowVersion). */
  replace(updated: T | null | undefined): void {
    if (!updated?.id) return;
    this.items.update((items) => items.map((item) => (item.id === updated.id ? updated : item)));
  }
}
