import {
  ChangeDetectionStrategy,
  Component,
  provideZonelessChangeDetection,
  signal,
} from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { HisHopeI18nService } from "./his-hope-i18n.service";
import { HisHopeTranslatePipe } from "./his-hope-translate.pipe";

@Component({
  selector: "hh-test-translate-child",
  standalone: true,
  imports: [HisHopeTranslatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="child">{{ "test.title" | hhTranslate: "Fallback title" }}</span>`,
})
class TranslateChildComponent {}

@Component({
  selector: "hh-test-translate-host",
  standalone: true,
  imports: [HisHopeTranslatePipe, TranslateChildComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="greeting">{{ "test.greeting" | hhTranslate: "Hi" : { name: name() } }}</span>
    <span class="remote">{{ "test.remoteOnly" | hhTranslate: "Remote fallback" }}</span>
    <hh-test-translate-child />
  `,
})
class TranslateHostComponent {
  readonly name = signal("Ada");
}

describe("HisHopeTranslatePipe", () => {
  let i18n: HisHopeI18nService;

  beforeEach(() => {
    localStorage.removeItem("hh-locale");
    TestBed.configureTestingModule({
      imports: [TranslateHostComponent],
      providers: [provideZonelessChangeDetection()],
    });
    i18n = TestBed.inject(HisHopeI18nService);
    i18n.registerLocale("test-a", {
      test: { greeting: "Hello {{name}}", title: "Title A" },
    });
    i18n.registerLocale("test-b", {
      test: { greeting: "Xin chao {{name}}", title: "Title B" },
    });
    i18n.setLocale("test-a", false);
  });

  afterEach(() => {
    localStorage.removeItem("hh-locale");
    document.documentElement.lang = "";
  });

  function text(root: HTMLElement, selector: string): string {
    return root.querySelector(selector)?.textContent?.trim() ?? "";
  }

  it("re-renders nested OnPush views when the locale switches at runtime", async () => {
    const fixture = TestBed.createComponent(TranslateHostComponent);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(text(root, ".greeting")).toBe("Hello Ada");
    expect(text(root, ".child")).toBe("Title A");

    i18n.setLocale("test-b", false);
    await fixture.whenStable();

    expect(text(root, ".greeting")).toBe("Xin chao Ada");
    expect(text(root, ".child")).toBe("Title B");
  });

  it("re-renders OnPush views when a remote dictionary is registered", async () => {
    const fixture = TestBed.createComponent(TranslateHostComponent);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(text(root, ".remote")).toBe("Remote fallback");

    i18n.registerTranslations("test-a", { "test.remoteOnly": "From server" });
    await fixture.whenStable();

    expect(text(root, ".remote")).toBe("From server");
  });

  it("updates when params change and memoizes otherwise", async () => {
    const fixture = TestBed.createComponent(TranslateHostComponent);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const translate = spyOn(i18n, "t").and.callThrough();

    fixture.detectChanges();
    fixture.detectChanges();
    expect(translate).not.toHaveBeenCalled();

    fixture.componentInstance.name.set("Grace");
    await fixture.whenStable();
    expect(text(root, ".greeting")).toBe("Hello Grace");
    expect(translate.calls.allArgs().map(([key]) => key)).toEqual(["test.greeting"]);
  });

  it("returns cached results for identical inputs and recomputes after a version bump", () => {
    const pipe = TestBed.runInInjectionContext(() => new HisHopeTranslatePipe());
    const translate = spyOn(i18n, "t").and.callThrough();
    const params = { name: "Ada" };

    expect(pipe.transform("test.greeting", "Hi", params)).toBe("Hello Ada");
    expect(pipe.transform("test.greeting", "Hi", { name: "Ada" })).toBe("Hello Ada");
    expect(translate).toHaveBeenCalledTimes(1);

    params.name = "Linus";
    expect(pipe.transform("test.greeting", "Hi", params)).toBe("Hello Linus");
    expect(translate).toHaveBeenCalledTimes(2);

    i18n.registerTranslations("test-a", { "test.greeting": "Hey {{name}}" });
    expect(pipe.transform("test.greeting", "Hi", params)).toBe("Hey Linus");
    expect(translate).toHaveBeenCalledTimes(3);
  });
});
