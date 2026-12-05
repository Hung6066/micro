import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  inject,
} from "@angular/core";
import { AbstractControl } from "@angular/forms";
import { hisHopeControlState } from "./his-hope-control-state";
import { HisHopeValidationMessageRegistry } from "./his-hope-validation-message-registry";

/** Field-level validation message rendered below the Material outline. */
@Component({
  selector: "hh-mat-validation-error",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (message()) {
      <p class="hh-field-error" role="alert">{{ message() }}</p>
    }
  `,
  styles: [
    `
      :host {
        display: block;
      }
      .hh-field-error {
        margin: var(--space-2xs) 0 0;
        color: var(--color-danger);
        font-size: var(--font-size-caption, 12px);
        line-height: 1.45;
      }
    `,
  ],
})
export class HisHopeMaterialValidationErrorComponent {
  readonly control = input.required<AbstractControl>();
  readonly messages = input<Record<string, string>>({});
  private readonly registry = inject(HisHopeValidationMessageRegistry);

  private readonly controlState = hisHopeControlState(this.control);
  /** Localized message for the first error once touched or dirty; tracks form events. */
  readonly message = computed(() => {
    this.controlState();
    return this.registry.forControl(this.control(), this.messages());
  });
}
