import { ChangeDetectionStrategy, Component, Input, inject, signal } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import {
  HisHopeActionButtonComponent,
  HisHopeToastService,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { RequiresPermissionDirective } from "../directives/requires-permission.directive";
import { environment } from "../../../environments/environment";

/**
 * Downloads a Manufacturing CSV export (`GET /api/v1/manufacturing/{path}`): UTF-8 with BOM, header block
 * naming who exported and when. The server writes an "Export" row into the audit trail.
 * `<op-export-csv path="lots.csv" permission="manufacturing.inventory.manage|manufacturing.quality.inspect" />`
 */
@Component({
  selector: "op-export-csv",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeActionButtonComponent, HisHopeTranslatePipe, RequiresPermissionDirective],
  template: `
    <div class="export" [opRequires]="permission">
      <hh-action-button kind="secondary" icon="download" (pressed)="download()" [disabled]="busy()"
        [label]="'operator.export.csv' | hhTranslate: 'Export CSV'" />
    </div>
  `,
  styles: [`.export { display: flex; justify-content: flex-end; margin: 0 0 var(--space-sm, 8px); }`],
})
export class ExportCsvButtonComponent {
  /** Path under /api/v1/manufacturing, e.g. "deviations.csv". */
  @Input({ required: true }) path = "";
  /** Permission code(s) the export needs; "a|b" means any of. */
  @Input() permission = "";
  /** Optional query parameters (the same filters as the list). */
  @Input() params: Record<string, string | number | boolean | null | undefined> | null = null;

  readonly busy = signal(false);
  private readonly http = inject(HttpClient);
  private readonly toast = inject(HisHopeToastService);
  private readonly errors = inject(HisHopeApiErrorMessageService);

  download(): void {
    const base = "manufacturingApiUrl" in environment ? (environment.manufacturingApiUrl as string | undefined) : undefined;
    if (!base || !this.path) return;
    const params: Record<string, string> = {};
    for (const [key, value] of Object.entries(this.params ?? {})) {
      if (value !== null && value !== undefined && value !== "") params[key] = String(value);
    }
    this.busy.set(true);
    this.http.get(`${base}/${this.path}`, { params, responseType: "blob" }).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = `${this.path.replace(/\.csv$/, "")}-${new Date().toISOString().slice(0, 10)}.csv`;
        link.click();
        URL.revokeObjectURL(url);
        this.busy.set(false);
      },
      error: (error) => {
        this.toast.error(this.errors.message(error, "operator.export.failed"));
        this.busy.set(false);
      },
    });
  }
}
