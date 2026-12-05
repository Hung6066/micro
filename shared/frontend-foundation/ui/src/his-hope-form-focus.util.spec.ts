import { focusFirstInvalidControl } from "./his-hope-form-focus.util";

describe("focusFirstInvalidControl", () => {
  let container: HTMLElement;

  // Render into an own container: replacing document.body would also remove
  // the Jasmine HTML reporter and break the end of the run.
  beforeEach(() => {
    container = document.createElement("div");
    document.body.appendChild(container);
  });

  afterEach(() => container.remove());

  it("focuses the first invalid Material field in a host", () => {
    container.innerHTML = `
      <form>
        <div class="mat-mdc-form-field hh-mat-field mat-form-field-invalid">
          <input />
        </div>
        <div class="mat-mdc-form-field hh-mat-field mat-form-field-invalid">
          <textarea></textarea>
        </div>
      </form>
    `;
    const host = container.querySelector("form")!;
    const firstInput = host.querySelector("input") as HTMLInputElement;
    spyOn(firstInput, "focus");

    expect(focusFirstInvalidControl(host)).toBeTrue();
    expect(firstInput.focus).toHaveBeenCalled();
  });
});
