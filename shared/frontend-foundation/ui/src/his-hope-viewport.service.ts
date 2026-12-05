import { DOCUMENT } from "@angular/common";
import {
  DestroyRef,
  Injectable,
  Signal,
  inject,
  signal,
} from "@angular/core";

/** Viewport widths (px, inclusive) shared by responsive foundation components. */
export const HIS_HOPE_VIEWPORT_BREAKPOINTS = {
  compact: 600,
  medium: 1024,
} as const;

/**
 * Shared, signal-based media query state.
 *
 * Each query gets one `matchMedia` listener for the whole app, and its signal
 * only changes when the query flips, so consumers re-render on breakpoint
 * crossings instead of on every `resize` event.
 */
@Injectable({ providedIn: "root" })
export class HisHopeViewportService {
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly queries = new Map<string, Signal<boolean>>();
  private readonly cleanups: Array<() => void> = [];

  /** True at or below 600 px. */
  readonly compact = this.matches(
    `(max-width: ${HIS_HOPE_VIEWPORT_BREAKPOINTS.compact}px)`,
  );
  /** True at or below 1024 px (includes compact). */
  readonly mediumOrSmaller = this.matches(
    `(max-width: ${HIS_HOPE_VIEWPORT_BREAKPOINTS.medium}px)`,
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.cleanups.forEach((cleanup) => cleanup());
      this.cleanups.length = 0;
    });
  }

  /** Signal that tracks a CSS media query; returns false where `matchMedia` is unavailable. */
  matches(query: string): Signal<boolean> {
    const existing = this.queries.get(query);
    if (existing) return existing;
    const media =
      typeof this.window?.matchMedia === "function"
        ? this.window.matchMedia(query)
        : null;
    const state = signal(media?.matches ?? false);
    if (media) {
      const listener = (event: MediaQueryListEvent) => state.set(event.matches);
      media.addEventListener("change", listener);
      this.cleanups.push(() => media.removeEventListener("change", listener));
    }
    const readonly = state.asReadonly();
    this.queries.set(query, readonly);
    return readonly;
  }
}
