import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnChanges, Output, inject } from "@angular/core";
import { DatePipe } from "@angular/common";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbAccessApiService, DbAccessAuditRecord } from "../../../core/services/db-access-api.service";

export const HISTORY_TAKE = 500;

/** Client-side filter of the user's own statements (search in the normalized text, outcome). */
export function filterHistory(records: DbAccessAuditRecord[], search: string, outcome: string): DbAccessAuditRecord[] {
  const q = search.trim().toLowerCase();
  return records.filter(
    (record) =>
      !!record.statementNormalized &&
      (!outcome || record.outcome === outcome) &&
      (!q || record.statementNormalized.toLowerCase().includes(q) || record.db.toLowerCase().includes(q)),
  );
}

/**
 * The user's own query history (Supabase-like, item 3): statements from the gateway audit (normalized, no
 * literals), this database or all, with search and an outcome filter; open one in a new editor tab.
 */
@Component({
  selector: "app-query-history",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, HisHopeTranslatePipe],
  template: `
    <div class="bar">
      <input
        type="search"
        [value]="search"
        (input)="search = $any($event.target).value"
        [placeholder]="'admin.dbAccessSearchHistory' | hhTranslate: 'Search statements'"
        [attr.aria-label]="'admin.dbAccessSearchHistory' | hhTranslate: 'Search statements'"
      />
      <select [value]="outcome" (change)="outcome = $any($event.target).value" [attr.aria-label]="'admin.dbAccessOutcome' | hhTranslate: 'Outcome'">
        <option value="">{{ "admin.all" | hhTranslate: "All" }}</option>
        <option value="ok">ok</option>
        <option value="blocked">blocked</option>
        <option value="error">error</option>
      </select>
      <label>
        <input type="checkbox" [checked]="allDatabases" (change)="setAll($any($event.target).checked)" />
        {{ "admin.dbAccessAllDatabases" | hhTranslate: "All databases" }}
      </label>
      <button type="button" class="link" (click)="load()" [disabled]="loading">{{ "admin.refresh" | hhTranslate: "Refresh" }}</button>
      <span class="muted">{{ visible.length }} / {{ records.length }}</span>
    </div>
    <table>
      <thead>
        <tr>
          <th scope="col">{{ "admin.time" | hhTranslate: "Time" }}</th>
          @if (allDatabases) {
            <th scope="col">{{ "admin.dbAccessDatabase" | hhTranslate: "Database" }}</th>
          }
          <th scope="col">{{ "admin.dbAccessStatement" | hhTranslate: "Statement (literals removed)" }}</th>
          <th scope="col">{{ "admin.dbAccessOutcome" | hhTranslate: "Outcome" }}</th>
          <th scope="col">{{ "admin.dbAccessRows" | hhTranslate: "Rows (read / changed)" }}</th>
          <th scope="col">ms</th>
          <th scope="col"><span class="sr-only">{{ "admin.actions" | hhTranslate: "Actions" }}</span></th>
        </tr>
      </thead>
      <tbody>
        @for (record of visible; track record.id) {
          <tr>
            <td class="nowrap">{{ record.time | date: "short" }}</td>
            @if (allDatabases) {
              <td class="mono">{{ record.db }}</td>
            }
            <td class="mono statement" [title]="record.statementNormalized">{{ record.statementNormalized }}</td>
            <td [class.bad]="record.outcome !== 'ok'">{{ record.outcome }}{{ record.blockReason ? ": " + record.blockReason : "" }}</td>
            <td>{{ record.rowsReturned }}{{ record.rowsAffected ? " / " + record.rowsAffected : "" }}</td>
            <td>{{ record.durationMs }}</td>
            <td><button type="button" class="link" (click)="open.emit(record.statementNormalized ?? '')">{{ "admin.dbAccessOpenInTab" | hhTranslate: "Open in tab" }}</button></td>
          </tr>
        } @empty {
          <tr>
            <td colspan="7" class="muted">{{ loading ? ("admin.loading" | hhTranslate: "Loading…") : ("admin.dbAccessNoAudit" | hhTranslate: "No statements yet.") }}</td>
          </tr>
        }
      </tbody>
    </table>
    <p class="muted">{{ "admin.dbAccessHistoryNote" | hhTranslate: "Values are replaced by $1, $2… in history; fill them in before running." }}</p>
  `,
  styles: [
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .bar {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      table {
        border-collapse: collapse;
        width: 100%;
        font-size: 0.8rem;
      }
      th,
      td {
        text-align: left;
        padding: var(--space-xs, 0.25rem);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        vertical-align: top;
      }
      .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .statement {
        max-width: 40rem;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .nowrap {
        white-space: nowrap;
      }
      .bad {
        color: var(--color-danger, #b91c1c);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
      }
      .link {
        background: none;
        border: 0;
        padding: 0;
        cursor: pointer;
        color: var(--color-primary, #1d4ed8);
      }
      .sr-only {
        position: absolute;
        width: 0.0625rem;
        height: 0.0625rem;
        overflow: hidden;
        clip: rect(0 0 0 0);
      }
    `,
  ],
})
export class QueryHistoryComponent implements OnChanges {
  private readonly api = inject(DbAccessApiService);
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) db!: string;
  @Output() open = new EventEmitter<string>();

  records: DbAccessAuditRecord[] = [];
  search = "";
  outcome = "";
  allDatabases = false;
  loading = false;

  get visible(): DbAccessAuditRecord[] {
    return filterHistory(this.records, this.search, this.outcome);
  }

  ngOnChanges(): void {
    this.load();
  }

  setAll(value: boolean): void {
    this.allDatabases = value;
    this.load();
  }

  load(): void {
    this.loading = true;
    this.api.audit({ mine: true, db: this.allDatabases ? undefined : this.db, take: HISTORY_TAKE }).subscribe({
      next: (records) => {
        this.records = records;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.loading = false;
        this.cdr.markForCheck();
      },
    });
  }
}
