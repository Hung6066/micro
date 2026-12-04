import { ApplicationRef, EnvironmentInjector, Injectable, InjectionToken, createComponent, inject } from "@angular/core";
import { DOCUMENT } from "@angular/common";
import { HttpClient } from "@angular/common/http";
import { EMPTY, Observable, defer, expand, last, map } from "rxjs";
import { environment } from "../../../environments/environment";
import { ManufacturingPage, ManufacturingPageRequest } from "../utils/server-paged-list";
import { PrintDocument, PrintDocumentComponent } from "./print-document.component";

/** The most rows one printout holds; the operator stops fetching pages there (the API checks it too). */
export const MAX_PRINT_ROWS = 5000;
/** Rows asked per page while collecting a printout (the API's page size limit). */
export const PRINT_FETCH_PAGE_SIZE = 200;

/** Lists that can be printed, named as their CSV export (`GET /{list}.csv`). */
export type PrintableList = "lots" | "production-orders" | "production-batches" | "quality-inspections" | "deviations" | "capas" | "purchase-orders";

/** What gets printed, for the audit log: a list, or the recall report of one lot. */
export type PrintTarget = { list: PrintableList } | { recallLotId: string };

/** Body of `POST .../print-log`. */
export interface PrintLogRequest {
  filters: Record<string, string>;
  rowCount: number;
  truncated: boolean;
}

/** The audit row the API wrote for the print; who and when go on the printout. */
export interface PrintLogResult {
  auditEventId: string;
  list: string;
  format: string;
  tenantKey: string;
  actor: string;
  recordedAt: string;
  rowCount: number;
  truncated: boolean;
}

/** Every row of a filtered list, up to the print limit. */
export interface CollectedRows<T> {
  items: T[];
  /** Rows the list has in total (may be more than `items`). */
  totalCount: number;
  /** True when the list had more than {@link MAX_PRINT_ROWS} rows and the printout was cut. */
  truncated: boolean;
}

/** Base URL of the Manufacturing API (`.../api/v1/manufacturing`), null when this shell has none. */
export const MANUFACTURING_PRINT_API_URL = new InjectionToken<string | null>("MANUFACTURING_PRINT_API_URL", {
  providedIn: "root",
  factory: () => ("manufacturingApiUrl" in environment ? (environment.manufacturingApiUrl as string | undefined) ?? null : null),
});

/** Opens the browser print dialog; a token so tests can replace it. */
export const OPERATOR_PRINT_DIALOG = new InjectionToken<() => void>("OPERATOR_PRINT_DIALOG", {
  providedIn: "root",
  factory: () => {
    const view = inject(DOCUMENT).defaultView;
    return () => view?.print();
  },
});

/**
 * Plan 2.3 / 2.4: printable documents (saved as PDF through the browser's print dialog) instead of a
 * server-side PDF library. Collects every page of a filtered list, records the print in the
 * Manufacturing audit trail exactly like a CSV export (the API writes an "Export" row with format
 * "print"), then mounts the document under `<body>` and opens the print dialog.
 */
@Injectable({ providedIn: "root" })
export class OperatorPrintService {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly appRef = inject(ApplicationRef);
  private readonly injector = inject(EnvironmentInjector);
  private readonly openDialog = inject(OPERATOR_PRINT_DIALOG);
  private readonly apiUrl = inject(MANUFACTURING_PRINT_API_URL);
  private mounted: { destroy: () => void } | null = null;

  /**
   * Reads a server-paged list page by page with the same filters and search until every row is
   * read or {@link MAX_PRINT_ROWS} is reached. A server that still answers the legacy array (one
   * "page" holding everything) stops after the first request.
   */
  collectAll<T>(
    fetchPage: (request: ManufacturingPageRequest) => Observable<ManufacturingPage<T>>,
    search?: string | null,
    maxRows = MAX_PRINT_ROWS,
  ): Observable<CollectedRows<T>> {
    const q = search?.trim();
    const pageSize = Math.min(PRINT_FETCH_PAGE_SIZE, maxRows);
    const request = (page: number): ManufacturingPageRequest => ({ page, pageSize, ...(q ? { q } : {}) });
    const step = (page: number, collected: T[]) =>
      fetchPage(request(page)).pipe(
        map((result) => ({
          page,
          items: collected.concat(result.items).slice(0, maxRows),
          totalCount: Math.max(result.totalCount, collected.length + result.items.length),
          lastPage: result.items.length === 0 || result.items.length < result.pageSize || result.page !== page,
        })),
      );
    return step(1, []).pipe(
      expand((state) =>
        state.lastPage || state.items.length >= maxRows || state.items.length >= state.totalCount
          ? EMPTY
          : step(state.page + 1, state.items),
      ),
      last(),
      map((state) => ({ items: state.items, totalCount: state.totalCount, truncated: state.totalCount > state.items.length })),
    );
  }

  /** Writes the audit row for a print (`POST /exports/{list}/print-log` or `/lots/{id}/recall-report/print-log`). */
  logPrint(target: PrintTarget, request: PrintLogRequest): Observable<PrintLogResult> {
    const path = "list" in target
      ? `exports/${target.list}/print-log`
      : `lots/${encodeURIComponent(target.recallLotId)}/recall-report/print-log`;
    return defer(() => this.http.post<PrintLogResult>(`${this.base()}/${path}`, request));
  }

  /** Mounts the document under `<body>`, hides the app while printing and opens the print dialog. */
  print(document: PrintDocument): void {
    this.cleanup();
    const body = this.document.body;
    const ref = createComponent(PrintDocumentComponent, { environmentInjector: this.injector });
    ref.setInput("document", document);
    this.appRef.attachView(ref.hostView);
    body.appendChild(ref.location.nativeElement);
    ref.changeDetectorRef.detectChanges();
    body.classList.add("op-printing");

    const view = this.document.defaultView;
    const afterPrint = () => this.cleanup();
    this.mounted = {
      destroy: () => {
        view?.removeEventListener("afterprint", afterPrint);
        body.classList.remove("op-printing");
        this.appRef.detachView(ref.hostView);
        ref.destroy();
        ref.location.nativeElement.remove();
      },
    };
    // Browsers fire afterprint when the dialog closes (printed, saved as PDF or cancelled).
    view?.addEventListener("afterprint", afterPrint);
    this.openDialog();
  }

  /** Removes the printed document, if any (also done on afterprint and before the next print). */
  cleanup(): void {
    const mounted = this.mounted;
    this.mounted = null;
    mounted?.destroy();
  }

  private base(): string {
    if (!this.apiUrl) throw new Error("Manufacturing API is not configured for this shell.");
    return this.apiUrl;
  }
}
