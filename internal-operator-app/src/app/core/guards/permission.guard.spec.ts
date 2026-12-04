import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { Router, UrlTree, provideRouter } from "@angular/router";
import { Observable, firstValueFrom } from "rxjs";
import { requirePermission } from "./permission.guard";
import { environment } from "../../../environments/environment";

describe("requirePermission", () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function run(...codes: string[]): Promise<boolean | UrlTree> {
    const result = TestBed.runInInjectionContext(() => requirePermission(...codes)({} as never, {} as never));
    return firstValueFrom(result as Observable<boolean | UrlTree>);
  }

  it("opens the page for a user holding one of the codes", async () => {
    const outcome = run("commerce.orders.view", "commerce.orders.update");
    http.expectOne(`${environment.authApiUrl}/me`).flush({ permissions: ["commerce.orders.view"] });
    expect(await outcome).toBeTrue();
  });

  it("sends a user without the permission to the dashboard", async () => {
    const outcome = run("commerce.rfq.view");
    http.expectOne(`${environment.authApiUrl}/me`).flush({ permissions: ["commerce.orders.view"] });
    const tree = (await outcome) as UrlTree;
    expect(TestBed.inject(Router).serializeUrl(tree)).toBe("/dashboard");
  });

  it("opens the page when the permission list cannot load", async () => {
    const outcome = run("commerce.rfq.view");
    http.expectOne(`${environment.authApiUrl}/me`).flush("down", { status: 503, statusText: "Unavailable" });
    expect(await outcome).toBeTrue();
  });
});
