import { ChangeDetectionStrategy, Component, ElementRef, EventEmitter, HostListener, Output, ViewChild, computed, effect, inject, input, model } from '@angular/core';
import { HisHopePermissionService } from '@his-hope/frontend-foundation/auth';
import { HisHopeLazyTabs, HisHopeTabSelection } from './his-hope-lazy-tabs';

let nextTabsId = 0;

@Component({
  selector: 'hh-drawer',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `@if (open()) { <div class="hh-drawer-backdrop" (click)="close()"></div> } <aside #panel class="hh-drawer" [class.hh-drawer--open]="open()" [attr.aria-hidden]="!open()" [attr.aria-label]="label()" role="dialog" aria-modal="true"><button type="button" class="hh-drawer__close" (click)="close()" aria-label="Close"><span class="material-icons" aria-hidden="true">close</span></button><ng-content /></aside>`,
  styles: [`
    :host { display: contents; } .hh-drawer-backdrop { position: fixed; inset: 0; z-index: 1190; background: rgba(15, 35, 25, .28); } .hh-drawer { position: fixed; inset: 0 0 0 auto; z-index: 1200; width: min(420px, 92vw); padding: var(--space-2xl); transform: translateX(100%); visibility: hidden; overflow: auto; background: var(--surface-white); box-shadow: var(--shadow-drawer); transition: transform var(--motion-base) var(--ease-standard), visibility var(--motion-base); } .hh-drawer--open { transform: translateX(0); visibility: visible; } .hh-drawer__close { float: right; display: grid; place-items: center; width: var(--touch-target); height: var(--touch-target); border: 0; border-radius: var(--radius-button); background: transparent; color: var(--text-secondary); cursor: pointer; }
  `],
})
export class HisHopeDrawerComponent {
  readonly open = input(false);
  readonly label = input('Drawer');
  @Output() readonly closed = new EventEmitter<void>();
  @ViewChild('panel') private panel?: ElementRef<HTMLElement>;
  private previousFocus: HTMLElement | null = null;

  constructor() { effect(() => { if (this.open()) { this.previousFocus = typeof document === 'undefined' ? null : document.activeElement as HTMLElement; setTimeout(() => this.panel?.nativeElement.querySelector<HTMLElement>('button,input,select,textarea,a,[tabindex]:not([tabindex="-1"])')?.focus()); } }); }
  close(): void { this.closed.emit(); setTimeout(() => this.previousFocus?.focus()); }
  @HostListener('document:keydown.escape') onEscape(): void { if (this.open()) this.close(); }
  @HostListener('document:keydown.tab', ['$event']) onTab(event: Event): void { const keyboardEvent = event as KeyboardEvent; if (!this.open() || !this.panel) return; const focusables = Array.from(this.panel.nativeElement.querySelectorAll<HTMLElement>('button,input,select,textarea,a,[tabindex]:not([tabindex="-1"])')); if (!focusables.length) return; const first = focusables[0]; const last = focusables[focusables.length - 1]; if (keyboardEvent.shiftKey && document.activeElement === first) { keyboardEvent.preventDefault(); last.focus(); } else if (!keyboardEvent.shiftKey && document.activeElement === last) { keyboardEvent.preventDefault(); first.focus(); } }
}

@Component({
  selector: 'hh-popover',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<details #details class="hh-popover" (toggle)="onToggle()"><summary><ng-content select="[hhPopoverTrigger]" /></summary><div class="hh-popover__panel" role="dialog" (keydown)="onKeydown($event)"><ng-content /></div></details>`,
  styles: [`:host { display: inline-block; position: relative; min-width: 0; } .hh-popover { position: relative; } .hh-popover summary { list-style: none; cursor: pointer; } .hh-popover summary::-webkit-details-marker { display: none; } .hh-popover__panel { position: absolute; top: calc(100% + var(--space-sm)); right: 0; z-index: 10; width: min(320px, calc(100vw - var(--space-3xl))); min-width: 0; max-height: min(70vh, 480px); overflow: auto; padding: var(--space-md); border: 1px solid var(--border-default); border-radius: var(--radius-card); background: var(--surface-white); box-shadow: var(--shadow-dropdown); } @media (max-width: 640px) { .hh-popover__panel { position: fixed; top: auto; right: var(--size-timeline-rail); bottom: var(--size-timeline-rail); left: var(--size-timeline-rail); width: auto; max-height: 70vh; } }`],
})
export class HisHopePopoverComponent {
  @ViewChild('details') private details?: ElementRef<HTMLDetailsElement>;
  private previousFocus: HTMLElement | null = null;
  onToggle(): void { if (!this.details) return; if (this.details.nativeElement.open) { this.previousFocus = typeof document === 'undefined' ? null : document.activeElement as HTMLElement; setTimeout(() => this.details?.nativeElement.querySelector<HTMLElement>('.hh-popover__panel button,.hh-popover__panel a,[tabindex]:not([tabindex="-1"])')?.focus()); } else { setTimeout(() => this.previousFocus?.focus()); } }
  onKeydown(event: KeyboardEvent): void {
    if (event.key !== 'Tab' || !this.details?.nativeElement.open) return;
    const focusables = Array.from(this.details.nativeElement.querySelectorAll<HTMLElement>('.hh-popover__panel button,.hh-popover__panel a,.hh-popover__panel input,.hh-popover__panel select,.hh-popover__panel textarea,[tabindex]:not([tabindex="-1"])'));
    if (!focusables.length) return;
    const first = focusables[0]; const last = focusables[focusables.length - 1];
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
  }
  @HostListener('document:keydown.escape') onEscape(): void { if (this.details?.nativeElement.open) { this.details.nativeElement.open = false; this.onToggle(); } }
}

@Component({
  selector: 'hh-tabs',
  exportAs: 'hhTabs',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div class="hh-tabs" role="tablist" [attr.aria-label]="label()" (keydown)="onKeydown($event)"><ng-content /></div>`,
  styles: [`:host { display: block; margin: var(--space-md) 0 var(--space-xl); } .hh-tabs { display: flex; gap: var(--space-lg); overflow-x: auto; border-bottom: 1px solid var(--border-default); scrollbar-width: thin; } :host ::ng-deep .hh-tabs > button[role="tab"], :host ::ng-deep .hh-tabs > button { position: relative; min-height: var(--control-height); flex: 0 0 auto; padding: 0 0 var(--space-xs); border: 0; border-bottom: 2px solid transparent; border-radius: 0; background: transparent; color: var(--text-secondary); font: inherit; cursor: pointer; white-space: nowrap; transition: color var(--motion-fast) var(--ease-standard), transform var(--motion-fast) var(--ease-standard); } :host ::ng-deep .hh-tabs > button::after { content: ''; position: absolute; right: 0; bottom: -2px; left: 0; height: 2px; border-radius: var(--radius-pill); background: var(--color-primary); opacity: 0; transform: scaleX(0); transform-origin: center; transition: transform var(--motion-base) var(--ease-standard), opacity var(--motion-base) var(--ease-standard); } :host ::ng-deep .hh-tabs > button:hover { color: var(--text-primary); transform: translateY(-1px); } :host ::ng-deep .hh-tabs > button:hover::after { transform: scaleX(.58); opacity: .42; } :host ::ng-deep .hh-tabs > button.active, :host ::ng-deep .hh-tabs > button[aria-selected="true"] { background: transparent; border-bottom-color: transparent; color: var(--text-primary); font-weight: var(--font-weight-semibold); } :host ::ng-deep .hh-tabs > button.active::after, :host ::ng-deep .hh-tabs > button[aria-selected="true"]::after { transform: scaleX(1); opacity: 1; } :host ::ng-deep .hh-tabs > button:focus-visible { outline: var(--focus-ring-width) solid var(--color-focus); outline-offset: var(--focus-ring-offset); } @media (prefers-reduced-motion: reduce) { :host ::ng-deep .hh-tabs > button, :host ::ng-deep .hh-tabs > button::after { transition: none; } }`],
})
export class HisHopeTabsComponent implements HisHopeTabSelection {
  readonly label = input('Tabs');
  /** Key of the selected tab when the page drives selection itself (`[(activeTab)]`); buttons use `hhTab="key"`. */
  readonly activeTab = model<string | null>(null);
  /** Lazy-loading tabs controller: selection, ids and per-tab loading come from it. */
  readonly controller = input<HisHopeLazyTabs<string> | null>(null);
  private readonly idPrefix = `hh-tabs-${++nextTabsId}`;
  /** The active tab key: the controller's, else `activeTab`. */
  readonly active = computed(() => this.controller()?.active() ?? this.activeTab());
  /** Shows a tab (from a `hhTab` button click). */
  select(key: string): void { this.controller()?.select(key); this.activeTab.set(key); }
  tabId(key: string): string { return this.controller()?.tabId(key) ?? `${this.idPrefix}-tab-${key}`; }
  panelId(key: string): string { return this.controller()?.panelId(key) ?? `${this.idPrefix}-panel-${key}`; }
  isLoading(key: string): boolean { return this.controller()?.isLoading(key) ?? false; }
  onKeydown(event: KeyboardEvent): void { const tabs = Array.from((event.currentTarget as HTMLElement).querySelectorAll<HTMLElement>('[role="tab"]')); const index = tabs.indexOf(document.activeElement as HTMLElement); if (index < 0 || !['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return; event.preventDefault(); const next = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : (index + (event.key === 'ArrowRight' ? 1 : -1) + tabs.length) % tabs.length; tabs[next]?.focus(); }
}

@Component({
  selector: 'hh-breadcrumb',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<nav [attr.aria-label]="label()"><ol class="hh-breadcrumb"><ng-content /></ol></nav>`,
  styles: [`:host { display: block; } .hh-breadcrumb { display: flex; flex-wrap: wrap; gap: var(--space-sm); margin: 0; padding: 0; list-style: none; color: var(--text-secondary); font-size: var(--font-size-caption); } .hh-breadcrumb ::ng-deep li + li::before { content: '/'; margin-right: var(--space-sm); color: var(--text-muted); }`],
})
export class HisHopeBreadcrumbComponent { readonly label = input('Breadcrumb'); }

@Component({
  selector: 'hh-permission-button',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `@if (canRender() || showDenied()) { <button type="button" [disabled]="disabled() || !canRender()" [attr.aria-disabled]="disabled() || !canRender()" [attr.aria-describedby]="!canRender() ? deniedId : null" (click)="clicked.emit()"><ng-content /></button><span [id]="deniedId" class="hh-permission-denied">{{ deniedLabel() }}</span> }`,
  styles: [`:host { display: inline-block; } button { min-height: var(--control-height); padding: 0 var(--space-lg); border: 1px solid var(--button-secondary-border); border-radius: var(--radius-button); background: var(--button-secondary-bg); color: var(--button-secondary-text); font: inherit; font-weight: var(--button-font-weight); cursor: pointer; } button:disabled { cursor: not-allowed; opacity: .55; } .hh-permission-denied { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); }`],
})
export class HisHopePermissionButtonComponent {
  private readonly permissionService = inject(HisHopePermissionService);
  readonly deniedId = `hh-permission-denied-${Math.random().toString(36).slice(2)}`;
  readonly requiredPermission = input('');
  readonly requiredPermissions = input<string[]>([]);
  readonly permissionMode = input<'any' | 'all'>('all');
  readonly permissions = input<string[]>([]);
  readonly disabled = input(false);
  readonly showDenied = input(false);
  readonly deniedLabel = input('You do not have permission to perform this action.');
  @Output() readonly clicked = new EventEmitter<void>();
  canRender(): boolean {
    const required = this.requiredPermissions().length ? this.requiredPermissions() : (this.requiredPermission() ? [this.requiredPermission()] : []);
    if (!required.length) return true;
    const localPermissions = this.permissions();
    if (localPermissions.length) {
      return this.permissionMode() === 'any'
        ? required.some(permission => localPermissions.includes(permission))
        : required.every(permission => localPermissions.includes(permission));
    }
    return this.permissionMode() === 'any'
      ? this.permissionService.hasAny(required)
      : this.permissionService.hasAll(required);
  }
}
