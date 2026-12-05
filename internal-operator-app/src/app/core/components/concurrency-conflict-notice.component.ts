import { ChangeDetectionStrategy, Component, EventEmitter, Input, Output } from "@angular/core";
import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";

/**
 * Shown when a write was refused with 409 `concurrency_conflict` (plan 2.6): someone else changed the
 * record after this page loaded it. Nothing was saved; "Reload" re-fetches the record so the user
 * sees the latest version and decides again. The page never retries the write on its own.
 * `@if (conflict) { <op-concurrency-conflict (reload)="reloadAfterConflict()" /> }`
 */
@Component({
  selector: "op-concurrency-conflict",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeActionButtonComponent, HisHopeTranslatePipe],
  template: `
    <div class="conflict" role="alert" data-testid="concurrency-conflict">
      <span class="material-icons" aria-hidden="true">sync_problem</span>
      <p>{{ "errors.api.concurrencyConflict" | hhTranslate: "Someone else changed this record. Reload to see the latest version." }}</p>
      <hh-action-button kind="secondary" icon="refresh" [disabled]="busy"
        [label]="'operator.concurrency.reload' | hhTranslate: 'Reload'" (pressed)="reload.emit()" />
    </div>
  `,
  styles: [`
    .conflict { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-sm); margin: var(--space-sm) 0; padding: var(--space-sm) var(--space-md); border: 1px solid var(--color-warning, var(--border-subtle)); border-radius: var(--radius-control); background: var(--color-warning-subtle, var(--surface-muted)); color: var(--text-primary); }
    .conflict p { flex: 1 1 220px; margin: 0; }
    .conflict .material-icons { color: var(--color-warning, var(--text-secondary)); }
  `],
})
export class ConcurrencyConflictNoticeComponent {
  /** Disables the button while the reload runs. */
  @Input() busy = false;
  @Output() readonly reload = new EventEmitter<void>();
}
