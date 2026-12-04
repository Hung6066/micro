import {
  ChangeDetectionStrategy,
  booleanAttribute,
  Component,
  DestroyRef,
  ElementRef,
  EventEmitter,
  Input,
  Output,
  forwardRef,
  inject,
  signal,
} from "@angular/core";
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from "@angular/forms";
import { Observable, Subject, catchError, map, of, switchMap, tap, timer } from "rxjs";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ManufacturingPage, ManufacturingPageRequest, toManufacturingPage } from "../utils/server-paged-list";

/** Rows a picker shows per search: the first matches only, the user narrows by typing. */
export const ENTITY_PICKER_PAGE_SIZE = 20;

/** One server search of a picker: page 1, `pageSize` rows, the typed text as `q`. */
export type EntityPickerSearch<T> = (request: ManufacturingPageRequest) => Observable<ManufacturingPage<T> | T[]>;

let nextPickerId = 0;

/**
 * Search-as-you-type picker over a server-paged ManufacturingService list (plan 2.5). Replaces a
 * `<hh-select>` that loaded a legacy list capped at 100 rows: typing sends `q` (debounced) and the
 * first 20 matches of page 1 are offered. The value is the picked row's `id` (`""` for none), so it
 * binds like the select it replaces, with `[(ngModel)]` or `formControlName`; `required` works with
 * Angular's own validator. The picked row's label stays shown when later searches no longer
 * contain it. ARIA 1.2 combobox: arrows move, Enter picks, Escape closes, Home/End jump.
 *
 * ```html
 * <label for="inputLotId">Input lot
 *   <op-entity-picker inputId="inputLotId" name="inputLotId" [(ngModel)]="draft.inputLotId" required
 *     [search]="releasedLotSearch" [displayWith]="lotLabel" (selectedChange)="selectedLot = $event" />
 * </label>
 * ```
 */
@Component({
  selector: "op-entity-picker",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  providers: [{ provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => EntityPickerComponent), multi: true }],
  host: { "(focusout)": "onFocusOut($event)" },
  template: `
    <div class="field" [class.disabled]="disabled()">
      <span class="material-icons icon" aria-hidden="true">search</span>
      <input
        type="text"
        role="combobox"
        autocomplete="off"
        aria-autocomplete="list"
        [id]="inputId || ids.input"
        [attr.aria-label]="ariaLabel || null"
        [attr.aria-expanded]="open()"
        [attr.aria-controls]="ids.listbox"
        [attr.aria-activedescendant]="open() && activeIndex() >= 0 ? optionId(activeIndex()) : null"
        [attr.aria-required]="required || null"
        [attr.aria-describedby]="ids.status"
        [placeholder]="placeholder || ('operator.picker.placeholder' | hhTranslate: 'Type to search')"
        [value]="text()"
        [disabled]="disabled()"
        (input)="onInput($any($event.target).value)"
        (focus)="onFocus()"
        (click)="openPanel()"
        (keydown)="onKeydown($event)"
      />
      @if (selectedId() && !disabled()) {
        <button type="button" class="clear" (click)="clear()" [attr.aria-label]="'operator.picker.clear' | hhTranslate: 'Clear selection'">
          <span class="material-icons" aria-hidden="true">close</span>
        </button>
      }
    </div>
    <ul class="panel" role="listbox" [id]="ids.listbox" [hidden]="!open()" [attr.aria-label]="ariaLabel || null">
      @for (item of results(); track item.id; let index = $index) {
        <li
          role="option"
          [id]="optionId(index)"
          [class.active]="index === activeIndex()"
          [class.selected]="item.id === selectedId()"
          [attr.aria-selected]="item.id === selectedId()"
          (mousedown)="$event.preventDefault()"
          (click)="pick(item)"
          (mouseenter)="activeIndex.set(index)"
        >{{ displayWith(item) }}</li>
      }
      @if (statusText(); as note) { <li class="note" role="presentation" aria-hidden="true">{{ note }}</li> }
    </ul>
    <p class="visually-hidden" [id]="ids.status" aria-live="polite">{{ open() ? statusText() : "" }}</p>
  `,
  styles: [`
    :host { position: relative; display: block; min-width: 0; }
    .field { display: flex; align-items: center; gap: var(--space-2xs); min-height: var(--control-height); box-sizing: border-box; padding: 0 var(--space-sm); border: 1px solid var(--border-default); border-radius: var(--radius-card); background: var(--surface-white, var(--surface)); color: var(--text-primary); }
    .field:focus-within { border-color: var(--color-primary); outline: var(--focus-ring-width-strong, 2px) solid color-mix(in srgb, var(--color-primary) 20%, transparent); }
    .field.disabled { opacity: 0.6; }
    .field input { flex: 1; min-width: 0; border: 0; padding: var(--space-xs) 0; background: transparent; color: inherit; font: inherit; outline: none; }
    .icon { color: var(--text-secondary); font-size: 20px; }
    .clear { display: inline-flex; align-items: center; justify-content: center; border: 0; padding: var(--space-2xs); background: transparent; color: var(--text-secondary); cursor: pointer; border-radius: var(--radius-control); }
    .clear:focus-visible { outline: 2px solid var(--color-primary); }
    .clear .material-icons { font-size: 18px; }
    .panel { position: absolute; z-index: 20; top: 100%; left: 0; right: 0; margin: 4px 0 0; padding: var(--space-2xs); max-height: min(320px, 60vh); overflow: auto; list-style: none; box-sizing: border-box; border: 1px solid var(--border-default); border-radius: var(--radius-card); background: var(--surface-white, var(--surface)); box-shadow: var(--shadow-dropdown); }
    .panel li { padding: var(--space-sm) var(--space-md); border-radius: var(--radius-card); cursor: pointer; color: var(--text-primary); }
    .panel li.active { background: var(--surface-hover); }
    .panel li.selected { font-weight: var(--font-weight-semibold); color: var(--color-primary); }
    .panel li.note { cursor: default; padding: var(--space-xs) var(--space-md); color: var(--text-secondary); font-size: var(--font-size-caption); }
    .visually-hidden { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; margin: 0; }
  `],
})
export class EntityPickerComponent<T extends { id: string }> implements ControlValueAccessor {
  /** Fetches one page of matches; usually a `ManufacturingApiService.get*Page` with fixed filters. */
  @Input({ required: true }) search!: EntityPickerSearch<T>;
  /** Text of a row in the list and in the box once picked. */
  @Input({ required: true }) displayWith!: (item: T) => string;
  /** id of the text box, for `<label for>`. */
  @Input() inputId = "";
  /** Accessible name when the picker has no `<label for>`. */
  @Input() ariaLabel = "";
  @Input() placeholder = "";
  @Input({ transform: booleanAttribute }) required = false;
  /** Label of a value written from outside that no search has returned yet (e.g. a saved draft). */
  @Input() selectedLabel = "";
  @Input() pageSize = ENTITY_PICKER_PAGE_SIZE;
  @Input() debounceMs = 300;
  /** The picked row, or null when cleared. */
  @Output() readonly selectedChange = new EventEmitter<T | null>();

  private readonly i18n = inject(HisHopeI18nService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly ids = { input: `op-picker-${++nextPickerId}`, listbox: `op-picker-${nextPickerId}-list`, status: `op-picker-${nextPickerId}-status` };

  readonly text = signal("");
  readonly results = signal<T[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly failed = signal(false);
  readonly open = signal(false);
  readonly activeIndex = signal(-1);
  readonly selectedId = signal("");
  readonly disabled = signal(false);
  private selectedText = "";
  private searched = false;

  private onChange: (value: string) => void = () => undefined;
  private onTouched: () => void = () => undefined;
  private readonly terms = new Subject<{ q: string; immediate: boolean }>();

  constructor() {
    const subscription = this.terms
      .pipe(
        switchMap(({ q, immediate }) =>
          timer(immediate ? 0 : this.debounceMs).pipe(
            tap(() => { this.loading.set(true); this.failed.set(false); }),
            switchMap(() => {
              const request: ManufacturingPageRequest = { page: 1, pageSize: this.pageSize, ...(q ? { q } : {}) };
              return this.search(request).pipe(
                map((result) => toManufacturingPage(result, request)),
                catchError(() => { this.failed.set(true); return of<ManufacturingPage<T>>({ items: [], totalCount: 0, page: 1, pageSize: this.pageSize }); }),
              );
            }),
          ),
        ),
      )
      .subscribe((page) => {
        const items = page.items.slice(0, this.pageSize);
        this.results.set(items);
        this.total.set(Math.max(page.totalCount, items.length));
        this.loading.set(false);
        this.searched = true;
        const selected = items.findIndex((item) => item.id === this.selectedId());
        this.activeIndex.set(items.length ? Math.max(0, selected) : -1);
      });
    inject(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }

  optionId(index: number): string {
    return `${this.ids.listbox}-${index}`;
  }

  statusText(): string {
    this.i18n.locale();
    if (this.loading()) return this.i18n.t("operator.picker.loading", "Searching…");
    if (this.failed()) return this.i18n.t("operator.picker.failed", "Search failed. Type again to retry.");
    if (!this.searched) return "";
    const shown = this.results().length;
    if (!shown) return this.i18n.t("operator.picker.none", "No matches");
    if (this.total() > shown) return this.i18n.t("operator.picker.more", "First {{shown}} of {{total}} matches. Type to narrow.", { shown: String(shown), total: String(this.total()) });
    return this.i18n.t("operator.picker.count", "{{count}} matches", { count: String(shown) });
  }

  onFocus(): void {
    this.openPanel();
  }

  openPanel(): void {
    if (this.disabled() || this.open()) return;
    this.open.set(true);
    // Opening shows the first matches of what is in the box (all rows when it holds the picked label).
    this.terms.next({ q: this.currentQuery(), immediate: true });
  }

  onInput(value: string): void {
    this.text.set(value);
    this.open.set(true);
    this.terms.next({ q: value.trim(), immediate: false });
  }

  onKeydown(event: KeyboardEvent): void {
    const count = this.results().length;
    switch (event.key) {
      case "ArrowDown":
        event.preventDefault();
        if (!this.open()) { this.openPanel(); return; }
        if (count) this.activeIndex.set((this.activeIndex() + 1) % count);
        return;
      case "ArrowUp":
        event.preventDefault();
        if (!this.open()) { this.openPanel(); return; }
        if (count) this.activeIndex.set(this.activeIndex() <= 0 ? count - 1 : this.activeIndex() - 1);
        return;
      case "Home":
        if (this.open() && count) { event.preventDefault(); this.activeIndex.set(0); }
        return;
      case "End":
        if (this.open() && count) { event.preventDefault(); this.activeIndex.set(count - 1); }
        return;
      case "Enter":
        // Never submits the surrounding form while the list is open.
        if (this.open()) {
          event.preventDefault();
          const item = this.results()[this.activeIndex()];
          if (item) this.pick(item);
        }
        return;
      case "Escape":
        if (this.open()) { event.preventDefault(); this.close(); }
        return;
      case "Tab":
        this.close();
        return;
    }
  }

  pick(item: T): void {
    this.selectedId.set(item.id);
    this.selectedText = this.displayWith(item);
    this.text.set(this.selectedText);
    this.open.set(false);
    this.onChange(item.id);
    this.onTouched();
    this.selectedChange.emit(item);
  }

  clear(): void {
    const had = !!this.selectedId();
    this.selectedId.set("");
    this.selectedText = "";
    this.text.set("");
    if (had) {
      this.onChange("");
      this.selectedChange.emit(null);
    }
    this.onTouched();
    this.host.nativeElement.querySelector("input")?.focus();
  }

  onFocusOut(event: FocusEvent): void {
    const next = event.relatedTarget as Node | null;
    if (next && this.host.nativeElement.contains(next)) return;
    this.close();
    this.onTouched();
  }

  /** Closes the list. Text that was typed but not picked gives way to the picked label again. */
  private close(): void {
    this.open.set(false);
    if (!this.text().trim() && this.selectedId()) {
      // An emptied box means "no selection".
      this.selectedId.set("");
      this.selectedText = "";
      this.onChange("");
      this.selectedChange.emit(null);
      return;
    }
    this.text.set(this.selectedText);
  }

  private currentQuery(): string {
    const value = this.text().trim();
    return value && value === this.selectedText ? "" : value;
  }

  writeValue(value: unknown): void {
    const id = typeof value === "string" ? value : value == null ? "" : String(value);
    if (id === this.selectedId()) return;
    this.selectedId.set(id);
    if (!id) {
      this.selectedText = "";
    } else {
      const known = this.results().find((item) => item.id === id);
      this.selectedText = known ? this.displayWith(known) : this.selectedLabel || id;
    }
    this.text.set(this.selectedText);
  }

  registerOnChange(fn: (value: string) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(disabled: boolean): void {
    this.disabled.set(disabled);
    if (disabled) this.open.set(false);
  }
}
