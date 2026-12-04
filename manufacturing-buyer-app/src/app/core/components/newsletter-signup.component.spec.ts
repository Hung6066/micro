import { DOCUMENT } from "@angular/common";
import { PLATFORM_ID } from "@angular/core";
import { TestBed } from "@angular/core/testing";
import { provideRouter } from "@angular/router";
import { of } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { buyerLegalTranslations } from "../i18n/buyer-legal-translations";
import { ContentApiService } from "../services/content-api.service";
import { NewsletterSignupComponent } from "./newsletter-signup.component";

function legalI18n(document: Document, platformId: object): HisHopeI18nService {
  const i18n = new HisHopeI18nService(document, platformId);
  for (const [locale, translations] of Object.entries(buyerLegalTranslations)) {
    i18n.registerTranslations(locale, translations);
  }
  i18n.setLocale("vi-VN", false);
  return i18n;
}

describe("NewsletterSignupComponent consent", () => {
  let api: jasmine.SpyObj<ContentApiService>;

  beforeEach(() => {
    api = jasmine.createSpyObj<ContentApiService>("ContentApiService", ["subscribeNewsletter"]);
    api.subscribeNewsletter.and.returnValue(of({ id: "s1", email: "a@b.vn" }));
    TestBed.configureTestingModule({
      imports: [NewsletterSignupComponent],
      providers: [
        provideRouter([]),
        { provide: ContentApiService, useValue: api },
        { provide: HisHopeI18nService, useFactory: legalI18n, deps: [DOCUMENT, PLATFORM_ID] },
      ],
    });
  });

  function create() {
    const fixture = TestBed.createComponent(NewsletterSignupComponent);
    fixture.detectChanges();
    return fixture;
  }

  it("renders an unticked consent box, the privacy policy link and the unsubscribe link", async () => {
    const fixture = create();
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    const box = element.querySelector<HTMLInputElement>("[data-testid=newsletter-consent]");
    expect(box).not.toBeNull();
    expect(box!.checked).toBeFalse();
    const hrefs = Array.from(element.querySelectorAll("a")).map((a) => a.getAttribute("href"));
    expect(hrefs).toContain("/chinh-sach/bao-mat");
    expect(hrefs).toContain("/huy-nhan-tin");
  });

  it("does not subscribe without consent", () => {
    const component = create().componentInstance;
    component.email = "reader@example.vn";

    component.submit();

    expect(api.subscribeNewsletter).not.toHaveBeenCalled();
    expect(component.statusKey()).toBe("buyer.legal.newsletter.consentRequired");
  });

  it("subscribes once consent is given, then clears the e-mail and the consent", () => {
    const component = create().componentInstance;
    component.email = "  reader@example.vn ";
    component.consent.set(true);

    component.submit();

    expect(api.subscribeNewsletter).toHaveBeenCalledOnceWith("reader@example.vn");
    expect(component.statusKey()).toBe("buyer.newsletter.success");
    expect(component.email).toBe("");
    expect(component.consent()).toBeFalse();
  });

  it("ticking the box in the form gives consent", async () => {
    const fixture = create();
    await fixture.whenStable();
    const box = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>("[data-testid=newsletter-consent]")!;

    box.click();
    fixture.detectChanges();

    expect(fixture.componentInstance.consent()).toBeTrue();
  });
});
