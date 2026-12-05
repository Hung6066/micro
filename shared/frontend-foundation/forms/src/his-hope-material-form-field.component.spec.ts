import {
  ChangeDetectionStrategy,
  Component,
  provideZonelessChangeDetection,
} from "@angular/core";
import {
  AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from "@angular/forms";
import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeMaterialFormFieldComponent } from "./his-hope-material-form-field.component";

@Component({
  standalone: true,
  imports: [ReactiveFormsModule, HisHopeMaterialFormFieldComponent],
  template: ` <hh-mat-form-field [control]="control" label="Name" /> `,
})
class HostComponent {
  readonly control = new FormControl("", { validators: Validators.required });
}

describe("HisHopeMaterialFormFieldComponent", () => {
  afterEach(() => localStorage.removeItem("hh-locale"));

  it("renders the shared label and localized required error", () => {
    TestBed.configureTestingModule({ imports: [HostComponent] });
    TestBed.inject(HisHopeI18nService).setLocale("en", false);
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();

    const control = fixture.componentInstance.control;
    control.markAsTouched();
    fixture.detectChanges();

    expect(
      fixture.nativeElement.querySelector("mat-label").textContent,
    ).toContain("Name");
    // The message renders below the Material outline (hh-mat-validation-error),
    // not inside a mat-error.
    expect(
      fixture.nativeElement.querySelector("hh-mat-validation-error .hh-field-error")
        ?.textContent,
    ).toContain("This field is required.");
  });

  describe("inside an OnPush zoneless dialog", () => {
    function requireNoteWhenFlagged(group: AbstractControl): ValidationErrors | null {
      const note = group.get("note");
      const required = group.get("flag")?.value === "yes" && !note?.value;
      // Mirrors admin client dialog: errors set silently by a group validator.
      note?.setErrors(required ? { required: true } : null, { emitEvent: false });
      return null;
    }

    @Component({
      standalone: true,
      imports: [ReactiveFormsModule, HisHopeMaterialFormFieldComponent],
      changeDetection: ChangeDetectionStrategy.OnPush,
      template: `
        <hh-mat-form-field class="name" [control]="form.controls.name" label="Name" />
        <hh-mat-form-field
          class="flag"
          kind="select"
          [control]="form.controls.flag"
          [options]="[{ value: 'no', label: 'No' }, { value: 'yes', label: 'Yes' }]"
          label="Flag"
        />
        <hh-mat-form-field class="note" [control]="form.controls.note" label="Note" />
      `,
    })
    class OnPushDialogComponent {
      readonly form = new FormGroup(
        {
          name: new FormControl("", { validators: Validators.required }),
          flag: new FormControl("no"),
          note: new FormControl(""),
        },
        { validators: requireNoteWhenFlagged },
      );
    }

    function errorText(root: HTMLElement, selector: string): string {
      return root.querySelector(`${selector} mat-error, ${selector} .hh-field-error`)
        ?.textContent?.trim() ?? "";
    }

    beforeEach(() => {
      TestBed.configureTestingModule({
        imports: [OnPushDialogComponent],
        providers: [provideZonelessChangeDetection()],
      });
      TestBed.inject(HisHopeI18nService).setLocale("en", false);
    });

    afterEach(() => localStorage.removeItem("hh-locale"));

    it("shows errors after markAllAsTouched without any DOM event", async () => {
      const fixture = TestBed.createComponent(OnPushDialogComponent);
      await fixture.whenStable();
      const root = fixture.nativeElement as HTMLElement;
      expect(errorText(root, ".name")).toBe("");

      fixture.componentInstance.form.markAllAsTouched();
      await fixture.whenStable();

      expect(errorText(root, ".name")).toContain("This field is required.");
      expect(
        root.querySelector(".name .mat-mdc-form-field")?.classList,
      ).toContain("mat-form-field-invalid");
    });

    it("shows an error set silently by a group validator after a sibling changes", async () => {
      const fixture = TestBed.createComponent(OnPushDialogComponent);
      const form = fixture.componentInstance.form;
      form.controls.note.markAsTouched();
      await fixture.whenStable();
      const root = fixture.nativeElement as HTMLElement;
      expect(errorText(root, ".note")).toBe("");

      form.controls.flag.setValue("yes");
      await fixture.whenStable();
      expect(errorText(root, ".note")).toContain("This field is required.");

      form.controls.note.setValue("filled");
      await fixture.whenStable();
      expect(errorText(root, ".note")).toBe("");
    });
  });
});
