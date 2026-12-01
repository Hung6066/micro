import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { describeConsoleError } from "./console-errors";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnInit, Output, inject } from "@angular/core";
import { DecimalPipe } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbStatsOrder, DbStatsResult } from "../../../core/services/db-access-api.service";
import { cacheHitPct, missingExtension } from "./advanced";

/**
 * Query performance (design 18.4): the slowest statements of this database from pg_stat_statements on the session's
 * server (replica for read grants, leader otherwise; shown as "source"). Texts are normalized ($n), never values.
 */
@Component({
  selector: "app-db-performance",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DecimalPipe, HisHopeTranslatePipe],
  template: `
    <div class="bar">
      <label>
        {{ "admin.dbAccessSortBy" | hhTranslate: "Sort by" }}
        <select [value]="order" (change)="setOrder($any($event.target).value)">
          <option value="total">{{ "admin.dbAccessStatsTotal" | hhTranslate: "Total time" }}</option>
          <option value="mean">{{ "admin.dbAccessStatsMean" | hhTranslate: "Mean time" }}</option>
          <option value="calls">{{ "admin.dbAccessStatsCalls" | hhTranslate: "Calls" }}</option>
        </select>
      </label>
      <button type="button" class="link" (click)="reload()" [disabled]="loading">{{ "admin.refresh" | hhTranslate: "Refresh" }}</button>
      @if (result) {
        <span class="muted">{{ "admin.dbAccessStatsSource" | hhTranslate: "Statistics from" }}: <strong>{{ result.source }}</strong></span>
      }
      @if (loading) {
        <span class="muted">{{ "admin.loading" | hhTranslate: "Loading…" }}</span>
      }
    </div>
    @if (extension) {
      <div class="banner warning" role="status">
        {{ "admin.dbAccessExtensionMissing" | hhTranslate: "This view needs a database extension that is not installed yet" }}: <code>{{ extension }}</code>
      </div>
    } @else if (failure) {
      <div class="banner danger" role="alert">{{ failure }}</div>
    }
    @if (result) {
      <div class="grid">
        <table>
          <thead>
            <tr>
              <th scope="col">{{ "admin.dbAccessStatement" | hhTranslate: "Statement (literals removed)" }}</th>
              <th scope="col" class="num">{{ "admin.dbAccessStatsCalls" | hhTranslate: "Calls" }}</th>
              <th scope="col" class="num">{{ "admin.dbAccessStatsTotal" | hhTranslate: "Total time" }} (ms)</th>
              <th scope="col" class="num">{{ "admin.dbAccessStatsMean" | hhTranslate: "Mean time" }} (ms)</th>
              <th scope="col" class="num">Max (ms)</th>
              <th scope="col" class="num">{{ "admin.dbAccessRowsLabel" | hhTranslate: "rows" }}</th>
              <th scope="col" class="num">{{ "admin.dbAccessCacheHit" | hhTranslate: "Cache hit" }}</th>
              <th scope="col"><span class="sr-only">{{ "admin.actions" | hhTranslate: "Actions" }}</span></th>
            </tr>
          </thead>
          <tbody>
            @for (stat of result.statements; track stat.queryid) {
              <tr>
                <td class="mono statement" [title]="stat.query">{{ stat.query }}</td>
                <td class="num">{{ stat.calls | number }}</td>
                <td class="num">{{ stat.total_ms | number: "1.0-1" }}</td>
                <td class="num">{{ stat.mean_ms | number: "1.0-2" }}</td>
                <td class="num">{{ stat.max_ms | number: "1.0-1" }}</td>
                <td class="num">{{ stat.rows | number }}</td>
                <td class="num">{{ hit(stat) === null ? "—" : (hit(stat) | number: "1.0-1") + " %" }}</td>
                <td><button type="button" class="link" (click)="open.emit(stat.query)">{{ "admin.dbAccessOpenInTab" | hhTranslate: "Open in tab" }}</button></td>
              </tr>
            } @empty {
              <tr>
                <td colspan="8" class="muted">{{ "admin.dbAccessStatsEmpty" | hhTranslate: "No statement statistics yet." }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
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
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      .grid {
        overflow: auto;
        max-height: 40rem;
      }
      table {
        width: 100%;
        border-collapse: collapse;
        font-size: 0.8rem;
      }
      th,
      td {
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        text-align: left;
        vertical-align: top;
      }
      .num {
        text-align: right;
        font-variant-numeric: tabular-nums;
        white-space: nowrap;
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
      .sr-only {
        position: absolute;
        width: thin;
        height: thin;
        overflow: hidden;
        clip: rect(0 0 0 0);
      }
    `,
  ],
})
export class PerformanceComponent implements OnInit {
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) load!: (order: DbStatsOrder) => Observable<DbStatsResult>;
  @Output() readonly open = new EventEmitter<string>();

  order: DbStatsOrder = "total";
  result: DbStatsResult | null = null;
  loading = false;
  extension: string | null = null;
  failure = "";

  readonly hit = cacheHitPct;

  ngOnInit(): void {
    this.reload();
  }

  setOrder(order: DbStatsOrder): void {
    this.order = order;
    this.reload();
  }

  reload(): void {
    this.loading = true;
    this.failure = "";
    this.extension = null;
    this.load(this.order).subscribe({
      next: (result) => {
        this.result = result;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.loading = false;
        this.extension = missingExtension(error);
        this.failure = this.extension ? "" : describeConsoleError(error, (_key, fallback) => fallback);
        this.cdr.markForCheck();
      },
    });
  }
}
