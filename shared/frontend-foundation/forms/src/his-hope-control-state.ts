import { Signal, effect, signal, untracked } from "@angular/core";
import { AbstractControl } from "@angular/forms";
import { Subscription } from "rxjs";

/**
 * Signal that changes whenever the control, or anything in its form tree,
 * emits a value, status, touched or pristine event.
 *
 * Reading it lets OnPush field components recompute `touched`/`dirty`/`errors`
 * when a parent calls `markAllAsTouched()`, `reset()`, `disable()`, or when a
 * group validator updates this control's errors after a sibling changed.
 * Errors set with `setErrors(..., { emitEvent: false })` and no other form
 * event are not observed. Must be called in an injection context.
 */
export function hisHopeControlState(
  control: Signal<AbstractControl>,
): Signal<number> {
  const version = signal(0);
  effect((onCleanup) => {
    const current = control();
    untracked(() => {
      const bump = () => version.update((value) => value + 1);
      const subscription = new Subscription();
      subscription.add(current.events.subscribe(bump));
      if (current.root !== current)
        subscription.add(current.root.events.subscribe(bump));
      // Catch up on anything that changed before the subscription existed.
      bump();
      onCleanup(() => subscription.unsubscribe());
    });
  });
  return version.asReadonly();
}
