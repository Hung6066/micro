import { ChangeDetectionStrategy, Component, DestroyRef, Input, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Observable, map, switchMap } from "rxjs";
import {
  HisHopeActionButtonComponent,
  HisHopeToastService,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { RequiresPermissionDirective } from "../directives/requires-permission.directive";
import { TenantContextService } from "../services/tenant-context.service";
import { ManufacturingPage, ManufacturingPageRequest } from "../utils/server-paged-list";
import { LIST_PRINT_DEFINITIONS } from "../print/list-print-definitions";
import { CollectedRows, MAX_PRINT_ROWS, OperatorPrintService, PrintLogResult, PrintableList } from "../print/operator-print.service";
import { PrintDocument } from "../print/print-document.component";
import { auditFooter, createPrintFormatter, printedByFields } from "../print/print-format";

type FilterValue = string | number | boolean | null | undefined;

/** Translated names of the list filters shown on a printout (the API's query parameter names). */
const FILTER_LABELS: Record<string, { labelKey: string; label: string }> = {
  q: { labelKey: "operator.print.filter.q", label: "Search" },
  status: { labelKey: "operator.print.filter.status", label: "Status" },
  disposition: { labelKey: "operator.print.filter.disposition", label: "Disposition" },
  lotId: { labelKey: "operator.print.filter.lotId", label: "Lot" },
  productionBatchId: { labelKey: "operator.print.filter.productionBatchId", label: "Batch" },
};

/**
 * Plan 2.4: "Print / PDF" next to `<op-export-csv>`. Prints the list as it is filtered on screen
 * (same filters and search): reads every page from the API up to {@link MAX_PRINT_ROWS} rows,
 * records the print in the audit trail (as a CSV export is), then opens the browser print dialog,
 * where the operator saves it as PDF. When the list is longer than the limit the printout says so.
 *
 * `<op-print-list list="capas" permission="manufacturing.quality.inspect" [source]="capaPrintSource" [search]="capaList.query().search" />`
 */
@Component({
  selector: "op-print-list",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeActionButtonComponent, HisHopeTranslatePipe, RequiresPermissionDirective],
  template: `
    <div class="print" [opRequires]="permission">
      <hh-action-button kind="secondary" icon="print" (pressed)="print()" [disabled]="busy()"
        [label]="'operator.print.button' | hhTranslate: 'Print / PDF'" />
    </div>
  `,
  styles: [`.print { display: flex; justify-content: flex-end; margin: 0 0 var(--space-sm, 8px); }`],
})
export class PrintListButtonComponent {
  /** The list, named as its CSV export. */
  @Input({ required: true }) list!: PrintableList;
  /** Permission code(s) the print needs (the CSV export's); "a|b" means any of. */
  @Input() permission = "";
  /** Reads one page of the list with the filters on screen (the page's own paged API call). */
  @Input({ required: true }) source!: (request: ManufacturingPageRequest) => Observable<ManufacturingPage<unknown>>;
  /** The filters the source applies, shown on the printout and logged (API parameter names). */
  @Input() filters: Record<string, FilterValue> | null = null;
  /** The list's search text (`q`). */
  @Input() search: string | null | undefined = null;

  readonly busy = signal(false);
  private readonly printer = inject(OperatorPrintService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);
  private tenantLabel: string | null = null;

  constructor() {
    inject(TenantContextService).activeTenantLabel$.pipe(takeUntilDestroyed()).subscribe((label) => (this.tenantLabel = label));
  }

  print(): void {
    if (this.busy() || !this.list || !this.source) return;
    const filters = this.usedFilters();
    this.busy.set(true);
    this.printer.collectAll(this.source, this.search)
      .pipe(
        switchMap((rows) =>
          this.printer.logPrint({ list: this.list }, { filters, rowCount: rows.items.length, truncated: rows.truncated })
            .pipe(map((log) => ({ rows, log }))),
        ),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({
        next: ({ rows, log }) => {
          this.busy.set(false);
          this.printer.print(this.buildDocument(rows, log, filters));
        },
        error: (error: unknown) => {
          this.busy.set(false);
          this.toast.error(this.errors.message(error, "operator.print.failed"));
        },
      });
  }

  /** The printable document for the collected rows; public for tests. */
  buildDocument(rows: CollectedRows<unknown>, log: PrintLogResult, filters: Record<string, string>): PrintDocument {
    const definition = LIST_PRINT_DEFINITIONS[this.list];
    const format = createPrintFormatter(this.i18n);
    const filterText = Object.entries(filters)
      .map(([name, value]) => `${FILTER_LABELS[name] ? this.i18n.t(FILTER_LABELS[name].labelKey, FILTER_LABELS[name].label) : name}: ${value}`)
      .join("; ");
    const count = rows.truncated
      ? this.i18n.t("operator.print.rowsOfTotal", "{{shown}} of {{total}}", { shown: rows.items.length, total: rows.totalCount })
      : String(rows.items.length);
    return {
      title: this.i18n.t(definition.titleKey, definition.title),
      fields: [
        ...printedByFields(this.i18n, log, this.tenantLabel),
        { label: this.i18n.t("operator.print.filters", "Filters"), value: filterText || this.i18n.t("operator.print.noFilters", "None (whole list)") },
        { label: this.i18n.t("operator.print.rows", "Rows"), value: count },
      ],
      notes: rows.truncated
        ? [this.i18n.t("operator.print.truncated", "Only the first {{max}} of {{total}} rows are printed. Narrow the filters or use Export CSV for the whole list.", { max: MAX_PRINT_ROWS, total: rows.totalCount })]
        : [],
      sections: [{
        title: this.i18n.t(definition.titleKey, definition.title),
        columns: definition.columns.map((column) => this.i18n.t(column.labelKey, column.label)),
        rows: rows.items.map((row) => definition.columns.map((column) => column.value(row, format))),
        emptyText: this.i18n.t("operator.print.empty", "No rows match these filters."),
      }],
      signatures: [],
      footer: auditFooter(this.i18n, log),
    };
  }

  private usedFilters(): Record<string, string> {
    const used: Record<string, string> = {};
    for (const [name, value] of Object.entries(this.filters ?? {})) {
      if (value !== null && value !== undefined && value !== "") used[name] = String(value).trim();
    }
    const q = this.search?.trim();
    if (q) used["q"] = q;
    return used;
  }
}
