import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { provideNoopAnimations } from "@angular/platform-browser/animations";
import { provideRouter } from "@angular/router";
import { ContentPageComponent } from "./content-page.component";

function endpoint(url: string): string {
  return "/" + url.replace(/\?.*$/, "").split("/").filter(Boolean).pop();
}

describe("ContentPageComponent (lazy tabs)", () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ContentPageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideNoopAnimations(), provideRouter([])],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function flushOpen(): string[] {
    const open = http.match(() => true);
    for (const request of open) request.flush({ items: [] });
    return open.map((request) => endpoint(request.request.url)).sort();
  }

  it("requests only the Articles tab (articles + the media its editor offers) on first open", () => {
    const fixture = TestBed.createComponent(ContentPageComponent);
    fixture.detectChanges();
    expect(flushOpen()).toEqual(["/articles", "/media"]);
  });

  it("loads Inquiries once on first activation, and Media not again", () => {
    const fixture = TestBed.createComponent(ContentPageComponent);
    fixture.detectChanges();
    flushOpen();
    const page = fixture.componentInstance;

    page.tabs.select("inquiries");
    fixture.detectChanges();
    expect(flushOpen()).toEqual(["/inquiries"]);

    page.tabs.select("media");
    page.tabs.select("articles");
    page.tabs.select("inquiries");
    fixture.detectChanges();
    expect(flushOpen()).toEqual([]);
  });
});
