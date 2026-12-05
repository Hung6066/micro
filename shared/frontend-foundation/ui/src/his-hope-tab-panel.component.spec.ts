import { Component, OnInit, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HisHopeTabsComponent } from './his-hope-navigation.component';
import { HIS_HOPE_TAB_PANEL_IMPORTS } from './his-hope-tab-panel.component';
import { HisHopeLazyTabs, hisHopeLazyTabs } from './his-hope-lazy-tabs';

let bodyCreated = 0;

@Component({ selector: 'hh-test-body', standalone: true, template: `body` })
class BodyComponent { constructor() { bodyCreated++; } }

@Component({
  standalone: true,
  imports: [HisHopeTabsComponent, HIS_HOPE_TAB_PANEL_IMPORTS, BodyComponent],
  template: `
    <hh-tabs #t="hhTabs" label="Sections" [(activeTab)]="active">
      <button hhTab="one">One</button><button hhTab="two">Two</button>
    </hh-tabs>
    <hh-tab-panel tab="one" [for]="t"><ng-template hhTabPanelContent><hh-test-body /><input class="field" /></ng-template></hh-tab-panel>
    <hh-tab-panel tab="two" [for]="t" [keepAlive]="keepAlive()"><ng-template hhTabPanelContent><p class="two">two</p><input class="field2" /></ng-template></hh-tab-panel>
  `,
})
class PlainTabsHostComponent {
  active: string | null = 'one';
  readonly keepAlive = signal(false);
}

@Component({
  standalone: true,
  imports: [HisHopeTabsComponent, HIS_HOPE_TAB_PANEL_IMPORTS],
  template: `
    <hh-tabs label="Sections" [controller]="tabs"><button hhTab="a">A</button><button hhTab="b">B</button></hh-tabs>
    <hh-tab-panel tab="a" [for]="tabs"><ng-template hhTabPanelContent><p class="a">a</p></ng-template></hh-tab-panel>
    <hh-tab-panel tab="b" [for]="tabs"><ng-template hhTabPanelContent><p class="b">b</p></ng-template></hh-tab-panel>
  `,
})
class ControllerTabsHostComponent implements OnInit {
  readonly loads: string[] = [];
  readonly tabs: HisHopeLazyTabs<'a' | 'b'> = hisHopeLazyTabs<'a' | 'b'>({ tabs: ['a', 'b'], idPrefix: 'ctl', loaders: { a: () => { this.loads.push('a'); }, b: () => { this.loads.push('b'); } } });
  ngOnInit(): void { this.tabs.start(); }
}

describe('hh-tabs with hhTab and hh-tab-panel', () => {
  describe('driven by [(activeTab)]', () => {
    let fixture: ComponentFixture<PlainTabsHostComponent>;
    const root = () => fixture.nativeElement as HTMLElement;
    const tabButtons = () => Array.from(root().querySelectorAll<HTMLButtonElement>('button[role=tab]'));
    const panels = () => Array.from(root().querySelectorAll<HTMLElement>('hh-tab-panel'));

    beforeEach(() => {
      bodyCreated = 0;
      TestBed.configureTestingModule({ imports: [PlainTabsHostComponent] });
      fixture = TestBed.createComponent(PlainTabsHostComponent);
      fixture.detectChanges();
    });

    it('wires role, ids, aria-selected/controls/labelledby and roving tabindex', () => {
      const [one, two] = tabButtons();
      const [panelOne, panelTwo] = panels();
      expect(one.getAttribute('aria-selected')).toBe('true');
      expect(two.getAttribute('aria-selected')).toBe('false');
      expect(one.getAttribute('tabindex')).toBe('0');
      expect(two.getAttribute('tabindex')).toBe('-1');
      expect(one.getAttribute('aria-controls')).toBe(panelOne.id);
      expect(panelOne.getAttribute('role')).toBe('tabpanel');
      expect(panelOne.getAttribute('aria-labelledby')).toBe(one.id);
      expect(panelTwo.getAttribute('aria-labelledby')).toBe(two.id);
      expect(one.classList).toContain('active');
    });

    it('creates only the active panel body, and switches on click (two-way activeTab)', () => {
      expect(bodyCreated).toBe(1);
      expect(root().querySelector('.two')).toBeNull();
      expect(panels()[1].hidden).toBeTrue();

      tabButtons()[1].click();
      fixture.detectChanges();
      expect(fixture.componentInstance.active).toBe('two');
      expect(root().querySelector('.two')).not.toBeNull();
      expect(root().querySelector('hh-test-body')).toBeNull();
      expect(panels()[0].hidden).toBeTrue();
    });

    it('destroys a left panel by default, and keeps a visited one with keepAlive', () => {
      fixture.componentInstance.keepAlive.set(true);
      tabButtons()[1].click();
      fixture.detectChanges();
      root().querySelector<HTMLInputElement>('.field2')!.value = 'typed';

      tabButtons()[0].click();
      fixture.detectChanges();
      expect(panels()[1].hidden).toBeTrue();
      expect(root().querySelector<HTMLInputElement>('.field2')!.value).toBe('typed');
      expect(bodyCreated).toBe(2);

      tabButtons()[1].click();
      fixture.detectChanges();
      expect(root().querySelector<HTMLInputElement>('.field2')!.value).toBe('typed');
    });

    it('keeps the arrow-key focus movement between tabs', () => {
      const [one, two] = tabButtons();
      one.focus();
      root().querySelector('.hh-tabs')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
      expect(document.activeElement).toBe(two);
    });
  });

  describe('driven by a HisHopeLazyTabs controller', () => {
    it('uses the controller for selection, ids and loading', () => {
      TestBed.configureTestingModule({ imports: [ControllerTabsHostComponent] });
      const fixture = TestBed.createComponent(ControllerTabsHostComponent);
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;
      expect(fixture.componentInstance.loads).toEqual(['a']);
      expect(root.querySelector('#ctl-tab-a')!.getAttribute('aria-controls')).toBe('ctl-panel-a');
      expect(root.querySelector('.b')).toBeNull();

      root.querySelector<HTMLButtonElement>('#ctl-tab-b')!.click();
      fixture.detectChanges();
      expect(fixture.componentInstance.tabs.active()).toBe('b');
      expect(fixture.componentInstance.loads).toEqual(['a', 'b']);
      expect(root.querySelector('.b')).not.toBeNull();
      expect(root.querySelector('.a')).toBeNull();
    });
  });
});
