import { ChangeDetectionStrategy, Component, EventEmitter, Input, Output } from "@angular/core";
import { DecimalPipe } from "@angular/common";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbIndexAdvice } from "../../../core/services/db-access-api.service";

/**
 * Index advisor result (design 18.6): hypothetical indexes (HypoPG, session-local) that the planner would use and that
 * cut the estimated cost by at least 20 %. No index is created; the CREATE statement opens in a tab.
 */
@Component({
  selector: "app-index-advice",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DecimalPipe, HisHopeTranslatePipe],
  template: `
    <p class="muted">
      {{ "admin.dbAccessIndexBaseline" | hhTranslate: "Estimated cost now" }}: {{ advice.baseline_cost | number: "1.0-2" }} ·
      {{ "admin.dbAccessIndexConsidered" | hhTranslate: "candidates tried" }}: {{ advice.considered }} ·
      {{ "admin.dbAccessIndexHypothetical" | hhTranslate: "hypothetical only, nothing was created" }}
    </p>
    <table>
      <thead>
        <tr>
          <th scope="col">{{ "admin.dbAccessIndexColumns" | hhTranslate: "Index on" }}</th>
          <th scope="col" class="num">{{ "admin.dbAccessIndexCost" | hhTranslate: "Estimated cost" }}</th>
          <th scope="col" class="num">{{ "admin.dbAccessIndexReduction" | hhTranslate: "Reduction" }}</th>
          <th scope="col">SQL</th>
          <th scope="col"><span class="sr-only">{{ "admin.actions" | hhTranslate: "Actions" }}</span></th>
        </tr>
      </thead>
      <tbody>
        @for (candidate of advice.candidates; track candidate.create_sql) {
          <tr>
            <td class="mono">{{ candidate.schema }}.{{ candidate.table }} ({{ candidate.columns.join(", ") }})</td>
            <td class="num">{{ candidate.cost | number: "1.0-2" }}</td>
            <td class="num">−{{ candidate.reduction_pct | number: "1.0-1" }} %</td>
            <td class="mono">{{ candidate.create_sql }}</td>
            <td><button type="button" class="link" (click)="open.emit(candidate.create_sql)">{{ "admin.dbAccessOpenInTab" | hhTranslate: "Open in tab" }}</button></td>
          </tr>
        } @empty {
          <tr>
            <td colspan="5" class="muted">{{ "admin.dbAccessIndexNone" | hhTranslate: "No index would cut the estimated cost by 20 % or more." }}</td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: [
    `
      .muted {
        margin: var(--space-xs, 0.25rem) 0;
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      table {
        width: 100%;
        border-collapse: collapse;
        font-size: 0.8rem;
      }
      th,
      td {
        padding: var(--space-xs, 0.25rem) var(--space-sm, 0.5rem);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        text-align: left;
      }
      .num {
        text-align: right;
        font-variant-numeric: tabular-nums;
        white-space: nowrap;
      }
      .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .link {
        border: none;
        background: none;
        color: var(--color-primary, #1d4ed8);
        cursor: pointer;
        font: inherit;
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
export class IndexAdviceComponent {
  @Input({ required: true }) advice!: DbIndexAdvice;
  @Output() readonly open = new EventEmitter<string>();
}
