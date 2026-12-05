import {
  ChangeDetectionStrategy,
  Component,
  inject,
  signal,
} from "@angular/core";
import {
  HisHopeDesignPreset,
  HisHopeDesignPresetId,
} from "../presets/design-preset.model";
import { HisHopeThemeService } from "./his-hope-theme.service";

/**
 * Plugs a full enterprise design system (fonts, colors, radii, button/table/
 * navigation shape) into the running app by switching `HisHopeThemeService`'s
 * active preset. Any of the 20 registry presets can be selected; no per-app
 * CSS is required because `_presets.scss` keys off the preset's declared
 * `components.*` variant rather than the preset id. The preset list comes
 * from the lazily loaded registry (`HisHopeThemeService.loadPresets()`).
 */
@Component({
  selector: "hh-preset-switcher",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <label class="hh-preset-switcher">
      <span class="hh-preset-switcher__label">{{ label }}</span>
      <select
        class="hh-preset-switcher__select"
        (change)="onChange($event)"
        [attr.aria-label]="label"
        [attr.aria-busy]="presets().length === 0"
      >
        @for (preset of presets(); track preset.id) {
          <option [value]="preset.id" [selected]="preset.id === theme.preset()">
            {{ preset.name }}
          </option>
        } @empty {
          <option [value]="theme.preset()" selected>{{ theme.preset() }}</option>
        }
      </select>
    </label>
  `,
  styles: [
    `
      :host {
        display: inline-block;
      }
      .hh-preset-switcher {
        display: inline-flex;
        align-items: center;
        gap: var(--space-sm);
        color: inherit;
      }
      .hh-preset-switcher__label {
        font-size: var(--font-size-label);
        font-weight: var(--font-weight-semibold);
      }
      .hh-preset-switcher__select {
        min-height: var(--touch-target);
        border: 1px solid var(--border-default);
        border-radius: var(--radius-button);
        padding: 0 var(--space-md);
        background: var(--surface-white);
        color: var(--text-primary);
        font: inherit;
      }
      .hh-preset-switcher__select:focus-visible {
        outline: 2px solid var(--color-focus);
        outline-offset: var(--focus-ring-width);
      }
    `,
  ],
})
export class HisHopePresetSwitcherComponent {
  readonly theme = inject(HisHopeThemeService);
  readonly label = "Design preset";
  readonly presets = signal<readonly HisHopeDesignPreset[]>([]);

  constructor() {
    this.theme.loadPresets().then(
      (presets) => this.presets.set(presets),
      (error: unknown) =>
        console.error("Failed to load the design preset registry", error),
    );
  }

  onChange(event: Event): void {
    const value = (event.target as HTMLSelectElement)
      .value as HisHopeDesignPresetId;
    void this.theme.setPreset(value);
  }
}
