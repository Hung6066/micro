import { Component, signal } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { RequiresPermissionDirective } from "./requires-permission.directive";
import { OperatorPermissionService } from "../services/operator-permission.service";

class FakePermissions {
  readonly granted = signal<ReadonlySet<string> | null>(null);
  canAny(codes: readonly string[]): boolean {
    const granted = this.granted();
    return codes.length === 0 || granted === null || codes.some((code) => granted.has(code));
  }
}

@Component({
  standalone: true,
  imports: [RequiresPermissionDirective],
  template: `
    <button id="single" opRequires="manufacturing.quality.approve">Approve</button>
    <button id="any" opRequires="manufacturing.recipe.manage | manufacturing.recipe.approve">Edit</button>
    <button id="list" [opRequires]="['manufacturing.audit.read']">Audit</button>
    <button id="none" opRequires="">Always</button>
  `,
})
class HostComponent {}

describe("RequiresPermissionDirective", () => {
  let permissions: FakePermissions;

  function render() {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const element = (id: string) => fixture.nativeElement.querySelector(`#${id}`) as HTMLElement;
    return { fixture, element };
  }

  beforeEach(() => {
    permissions = new FakePermissions();
    TestBed.configureTestingModule({
      imports: [HostComponent],
      providers: [{ provide: OperatorPermissionService, useValue: permissions }],
    });
  });

  it("shows every action while the permission list is unknown", () => {
    const { element } = render();
    for (const id of ["single", "any", "list", "none"]) {
      expect(element(id).style.display).toBe("");
      expect(element(id).getAttribute("aria-hidden")).toBeNull();
    }
  });

  it("hides actions the user lacks and keeps the ones they hold", () => {
    permissions.granted.set(new Set(["manufacturing.recipe.approve"]));
    const { element } = render();

    expect(element("single").style.display).toBe("none");
    expect(element("single").getAttribute("aria-hidden")).toBe("true");
    expect(element("any").style.display).toBe("");
    expect(element("list").style.display).toBe("none");
    expect(element("none").style.display).toBe("");
  });

  it("reacts when the permission list arrives later", () => {
    const { fixture, element } = render();
    expect(element("single").style.display).toBe("");

    permissions.granted.set(new Set());
    fixture.detectChanges();
    expect(element("single").style.display).toBe("none");
  });
});
