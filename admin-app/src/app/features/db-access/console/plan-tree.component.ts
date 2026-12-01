import { ChangeDetectionStrategy, Component, Input } from "@angular/core";
import { DecimalPipe } from "@angular/common";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { PlanRow } from "./sql-text";

/** EXPLAIN plan as an indented tree (node, cost, estimated rows); Seq Scans on large tables are flagged. */
@Component({
  selector: "app-plan-tree",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DecimalPipe, HisHopeTranslatePipe],
  template: `
    @if (!rows.length) {
      <p class="muted">{{ "admin.dbAccessPlanEmpty" | hhTranslate: "No plan." }}</p>
    } @else {
      <table>
        <thead>
          <tr>
            <th scope="col">{{ "admin.dbAccessPlanNode" | hhTranslate: "Node" }}</th>
            <th scope="col">{{ "admin.dbAccessPlanCost" | hhTranslate: "Cost (startup..total)" }}</th>
            <th scope="col">{{ "admin.dbAccessPlanRows" | hhTranslate: "Est. rows" }}</th>
            <th scope="col">{{ "admin.dbAccessPlanDetail" | hhTranslate: "Detail" }}</th>
          </tr>
        </thead>
        <tbody>
          @for (row of rows; track $index) {
            <tr [class.warn]="row.warning">
              <td [style.padding-left.rem]="0.25 + row.depth * 1.25">
                {{ row.depth ? "└ " : "" }}<strong>{{ row.node }}</strong>
                @if (row.relation) {
                  <span> on {{ row.relation }}</span>
                }
                @if (row.warning) {
                  <span class="badge" role="note">⚠ {{ row.warning }}</span>
                }
              </td>
              <td>{{ row.startupCost | number: "1.2-2" }}..{{ row.totalCost | number: "1.2-2" }}</td>
              <td>{{ row.rows | number }}</td>
              <td class="detail">{{ row.detail }}</td>
            </tr>
          }
        </tbody>
      </table>
    }
  `,
  styles: [
    `
      table {
        border-collapse: collapse;
        font-family: var(--font-mono, ui-monospace, monospace);
        font-size: 0.8rem;
        width: 100%;
      }
      th,
      td {
        text-align: left;
        padding: var(--space-xs, 0.25rem);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        vertical-align: top;
      }
      .warn {
        background: var(--color-warning-soft, #fef3c7);
      }
      .badge {
        margin-left: var(--space-sm);
        color: var(--color-warning, #b45309);
      }
      .detail {
        color: var(--color-text-muted, #6b7280);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
      }
    `,
  ],
})
export class PlanTreeComponent {
  @Input() rows: PlanRow[] = [];
}
