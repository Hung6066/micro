import { Component, ViewChild } from "@angular/core";
import { ComponentFixture, TestBed, fakeAsync, flush, tick } from "@angular/core/testing";
import { FormsModule, NgForm } from "@angular/forms";
import { Observable, of, throwError } from "rxjs";
import { EntityPickerComponent, ENTITY_PICKER_PAGE_SIZE } from "./entity-picker.component";
import type { ManufacturingPage, ManufacturingPageRequest } from "../utils/server-paged-list";

interface Row { id: string; code: string; name: string }

const row = (index: number): Row => ({ id: `id-${index}`, code: `S-${index}`, name: `Supplier ${index}` });
const page = (items: Row[], totalCount = items.length): ManufacturingPage<Row> => ({ items, totalCount, page: 1, pageSize: ENTITY_PICKER_PAGE_SIZE });

@Component({
  standalone: true,
  imports: [FormsModule, EntityPickerComponent],
  template: `
    <form #form="ngForm">
      <label for="supplier">Supplier
        <op-entity-picker inputId="supplier" name="supplier" [(ngModel)]="value" required
          [search]="search" [displayWith]="label" [selectedLabel]="selectedLabel" (selectedChange)="picked = $event" />
      </label>
    </form>
  `,
})
class HostComponent {
  @ViewChild("form", { static: true }) form!: NgForm;
  value = "";
  selectedLabel = "";
  picked: Row | null | undefined;
  search: jasmine.Spy<(request: ManufacturingPageRequest) => Observable<ManufacturingPage<Row> | Row[]>> = jasmine.createSpy("search");
  readonly label = (item: Row) => `${item.code} · ${item.name}`;
}

describe("EntityPickerComponent (search-as-you-type over a server-paged list)", () => {
  let fixture: ComponentFixture<HostComponent>;
  let host: HostComponent;

  const input = () => fixture.nativeElement.querySelector("input[role=combobox]") as HTMLInputElement;
  const options = () => Array.from(fixture.nativeElement.querySelectorAll("li[role=option]")) as HTMLElement[];
  const listbox = () => fixture.nativeElement.querySelector("ul[role=listbox]") as HTMLElement;
  const key = (name: string) => { input().dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true })); fixture.detectChanges(); };
  const type = (text: string) => { input().value = text; input().dispatchEvent(new Event("input")); fixture.detectChanges(); };
  const focus = () => { input().dispatchEvent(new Event("focus")); fixture.detectChanges(); };

  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [HostComponent] });
    fixture = TestBed.createComponent(HostComponent);
    host = fixture.componentInstance;
    host.search.and.callFake((request) => of(page(Array.from({ length: request.pageSize }, (_, index) => row(index + 1)), 135)));
  });

  function render(): void {
    fixture.detectChanges();
    tick();
    fixture.detectChanges();
  }

  it("is a labelled, required ARIA combobox that starts closed", fakeAsync(() => {
    render();
    expect(input().id).toBe("supplier");
    expect(input().getAttribute("aria-expanded")).toBe("false");
    expect(input().getAttribute("aria-autocomplete")).toBe("list");
    expect(input().getAttribute("aria-required")).toBe("true");
    expect(input().getAttribute("aria-controls")).toBe(listbox().id);
    expect(listbox().hidden).toBeTrue();
    expect(host.search).not.toHaveBeenCalled();
    // Angular's required validator applies: nothing picked yet.
    expect(host.form.valid).toBeFalse();
  }));

  it("opens on focus with the first 20 rows of page 1 and says there are more", fakeAsync(() => {
    render();
    focus();
    tick();
    fixture.detectChanges();

    expect(host.search).toHaveBeenCalledOnceWith({ page: 1, pageSize: 20 });
    expect(input().getAttribute("aria-expanded")).toBe("true");
    expect(options().length).toBe(20);
    expect(options()[0].textContent?.trim()).toBe("S-1 · Supplier 1");
    expect(listbox().textContent).toContain("First 20 of 135 matches");
  }));

  it("debounces typing and sends the text as q (one request for a burst of keys)", fakeAsync(() => {
    render();
    focus();
    tick();
    host.search.calls.reset();

    type("s");
    tick(100);
    type("s-1");
    tick(100);
    type("  s-12 ");
    expect(host.search).not.toHaveBeenCalled();
    tick(300);
    fixture.detectChanges();

    expect(host.search).toHaveBeenCalledOnceWith({ page: 1, pageSize: 20, q: "s-12" });
  }));

  it("moves with the arrow keys and picks with Enter (value is the row id, label shown, form not submitted)", fakeAsync(() => {
    render();
    focus();
    tick();
    fixture.detectChanges();

    key("ArrowDown");
    expect(input().getAttribute("aria-activedescendant")).toBe(options()[1].id);
    expect(options()[1].classList).toContain("active");
    key("ArrowUp");
    key("ArrowUp");
    expect(input().getAttribute("aria-activedescendant")).toBe(options()[19].id); // wraps to the last one
    key("Home");
    key("ArrowDown");

    const enter = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
    input().dispatchEvent(enter);
    fixture.detectChanges();
    tick();
    fixture.detectChanges();

    expect(enter.defaultPrevented).toBeTrue();
    expect(host.value).toBe("id-2");
    expect(host.picked).toEqual(row(2));
    expect(input().value).toBe("S-2 · Supplier 2");
    expect(input().getAttribute("aria-expanded")).toBe("false");
    expect(host.form.valid).toBeTrue();
  }));

  it("keeps the picked label when a later search no longer returns that row", fakeAsync(() => {
    render();
    focus();
    tick();
    fixture.detectChanges();
    options()[4].click();
    fixture.detectChanges();
    tick();
    expect(host.value).toBe("id-5");

    host.search.and.returnValue(of(page([row(90)], 1)));
    focus();
    tick();
    type("S-90");
    tick(300);
    fixture.detectChanges();
    expect(options().map((option) => option.textContent?.trim())).toEqual(["S-90 · Supplier 90"]);

    key("Escape");
    tick();
    expect(input().value).toBe("S-5 · Supplier 5");
    expect(host.value).toBe("id-5");
    expect(input().getAttribute("aria-expanded")).toBe("false");
  }));

  it("shows the given label for a value set from outside that no search has returned", fakeAsync(() => {
    host.value = "id-777";
    host.selectedLabel = "S-777 · Supplier 777";
    render();
    expect(input().value).toBe("S-777 · Supplier 777");
    expect(host.search).not.toHaveBeenCalled();

    host.value = "";
    fixture.detectChanges();
    tick();
    fixture.detectChanges();
    expect(input().value).toBe("");
  }));

  it("clears the selection with the clear button or by emptying the box", fakeAsync(() => {
    render();
    focus();
    tick();
    fixture.detectChanges();
    options()[0].click();
    fixture.detectChanges();
    tick();

    const clear = fixture.nativeElement.querySelector("button.clear") as HTMLButtonElement;
    expect(clear.getAttribute("aria-label")).toBe("Clear selection");
    clear.click();
    fixture.detectChanges();
    tick();
    expect(host.value).toBe("");
    expect(host.picked).toBeNull();

    options()[2].click();
    fixture.detectChanges();
    tick();
    expect(host.value).toBe("id-3");
    type("");
    key("Tab");
    tick();
    expect(host.value).toBe("");
    flush();
  }));

  it("works against a ManufacturingService that still answers the legacy array (first 20 only)", fakeAsync(() => {
    host.search.and.returnValue(of(Array.from({ length: 100 }, (_, index) => row(index + 1))));
    render();
    focus();
    tick();
    fixture.detectChanges();
    expect(options().length).toBe(20);
    expect(listbox().textContent).toContain("First 20 of 100 matches");
  }));

  it("says when nothing matches and when the search failed", fakeAsync(() => {
    host.search.and.returnValue(of(page([])));
    render();
    focus();
    tick();
    fixture.detectChanges();
    expect(listbox().textContent).toContain("No matches");

    host.search.and.returnValue(throwError(() => new Error("down")));
    type("x");
    tick(300);
    fixture.detectChanges();
    expect(options().length).toBe(0);
    expect(listbox().textContent).toContain("Search failed");
  }));
});
