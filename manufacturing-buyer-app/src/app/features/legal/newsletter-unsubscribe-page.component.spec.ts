import { TestBed } from "@angular/core/testing";
import { Title } from "@angular/platform-browser";
import { of, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { ContentApiService } from "../../core/services/content-api.service";
import { NewsletterUnsubscribePageComponent } from "./newsletter-unsubscribe-page.component";

describe("NewsletterUnsubscribePageComponent", () => {
  let api: jasmine.SpyObj<ContentApiService>;
  let component: NewsletterUnsubscribePageComponent;

  beforeEach(() => {
    api = jasmine.createSpyObj<ContentApiService>("ContentApiService", ["unsubscribeNewsletter"]);
    TestBed.configureTestingModule({
      providers: [
        { provide: ContentApiService, useValue: api },
        { provide: HisHopeI18nService, useValue: { t: (key: string) => key } },
        { provide: Title, useValue: { setTitle: () => undefined } },
      ],
    });
    component = TestBed.runInInjectionContext(() => new NewsletterUnsubscribePageComponent());
  });

  it("rejects an invalid e-mail without calling the API", () => {
    component.email = "not-an-email";
    component.submit();

    expect(api.unsubscribeNewsletter).not.toHaveBeenCalled();
    expect(component.statusKey()).toBe("buyer.legal.unsubscribe.invalid");
  });

  it("shows the same neutral confirmation after the API answers", () => {
    api.unsubscribeNewsletter.and.returnValue(of(undefined));
    component.email = " reader@example.vn ";

    component.submit();

    expect(api.unsubscribeNewsletter).toHaveBeenCalledOnceWith("reader@example.vn");
    expect(component.statusKey()).toBe("buyer.legal.unsubscribe.done");
    expect(component.done()).toBeTrue();
    expect(component.email).toBe("");
  });

  it("reports a failure", () => {
    api.unsubscribeNewsletter.and.returnValue(throwError(() => ({ status: 503 })));
    component.email = "reader@example.vn";

    component.submit();

    expect(component.statusKey()).toBe("buyer.legal.unsubscribe.error");
    expect(component.submitting()).toBeFalse();
  });
});
