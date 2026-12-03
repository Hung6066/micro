import { Component, ElementRef, effect, inject, signal, viewChild } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { OperatorConfirmService } from "../services/operator-confirm.service";

/** The single confirmation dialog of the operator shell; driven by OperatorConfirmService. */
@Component({
  selector: "op-confirm-dialog",
  standalone: true,
  imports: [FormsModule, HisHopeTranslatePipe],
  template: `
    <dialog #dialog class="confirm" (cancel)="$event.preventDefault(); settle(false)" aria-labelledby="op-confirm-title">
      @if (confirm.pending(); as request) {
        <form method="dialog" (ngSubmit)="settle(true)">
          <h2 id="op-confirm-title">{{ request.title }}</h2>
          <p>{{ request.message }}</p>
          @if (request.reason) {
            <label class="reason">
              <span>{{ (request.reason === 'required' ? 'operator.confirm.reasonRequired' : 'operator.confirm.reasonOptional') | hhTranslate: (request.reason === 'required' ? 'Reason (required)' : 'Reason (optional)') }}</span>
              <textarea name="reason" rows="3" [(ngModel)]="reasonText" [required]="request.reason === 'required'"></textarea>
            </label>
          }
          <div class="actions">
            <button type="button" class="secondary" (click)="settle(false)">{{ 'common.cancel' | hhTranslate: 'Cancel' }}</button>
            <button type="submit" [class.danger]="request.danger" class="primary"
                    [disabled]="request.reason === 'required' && !reasonText().trim()">{{ request.confirmLabel }}</button>
          </div>
        </form>
      }
    </dialog>
  `,
  styles: [`
    .confirm{border:1px solid var(--color-border);border-radius:var(--radius-lg,12px);padding:var(--space-5,20px);max-width:min(480px,calc(100vw - 32px));background:var(--surface-elevated,var(--color-surface));color:var(--color-text)}
    .confirm::backdrop{background:rgb(0 0 0 / 45%)}
    h2{margin:0 0 var(--space-2,8px);font-size:var(--font-size-title,1.125rem)}
    p{margin:0 0 var(--space-4,16px);color:var(--color-text-muted)}
    .reason{display:grid;gap:var(--space-1,4px);margin-bottom:var(--space-4,16px)}
    textarea{width:100%;box-sizing:border-box;font:inherit;padding:var(--space-2,8px);border:1px solid var(--color-border);border-radius:var(--radius-md,8px);background:var(--color-surface);color:inherit}
    .actions{display:flex;justify-content:flex-end;gap:var(--space-2,8px)}
    button{font:inherit;padding:var(--space-2,8px) var(--space-4,16px);border-radius:var(--radius-md,8px);border:1px solid var(--color-border);cursor:pointer;background:var(--color-surface);color:inherit}
    button.primary{background:var(--color-primary);border-color:var(--color-primary);color:var(--color-on-primary,#fff)}
    button.primary.danger{background:var(--color-danger);border-color:var(--color-danger)}
    button:disabled{opacity:.5;cursor:not-allowed}
  `],
})
export class OperatorConfirmDialogComponent {
  readonly confirm = inject(OperatorConfirmService);
  readonly reasonText = signal("");
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>("dialog");

  constructor() {
    effect(() => {
      const element = this.dialog().nativeElement;
      if (this.confirm.pending()) {
        this.reasonText.set("");
        if (!element.open) element.showModal();
      } else if (element.open) {
        element.close();
      }
    });
  }

  settle(confirmed: boolean): void {
    this.confirm.settle(confirmed, this.reasonText());
  }
}
