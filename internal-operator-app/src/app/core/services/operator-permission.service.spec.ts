import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { OperatorPermissionService } from "./operator-permission.service";
import { environment } from "../../../environments/environment";

describe("OperatorPermissionService", () => {
  let service: OperatorPermissionService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(OperatorPermissionService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it("allows everything until the permission list has loaded (the server still enforces)", () => {
    expect(service.loaded()).toBeFalse();
    expect(service.can("manufacturing.quality.approve")).toBeTrue();
    expect(service.canAny(["a", "b"])).toBeTrue();
  });

  it("loads the codes once from /me and then answers from them", () => {
    service.load();
    service.load();
    http.expectOne(`${environment.authApiUrl}/me`).flush({ permissions: ["manufacturing.quality.inspect"] });

    expect(service.loaded()).toBeTrue();
    expect(service.can("manufacturing.quality.inspect")).toBeTrue();
    expect(service.can("manufacturing.quality.approve")).toBeFalse();
    expect(service.canAny(["manufacturing.quality.approve", "manufacturing.quality.inspect"])).toBeTrue();
    expect(service.canAny(["manufacturing.quality.approve"])).toBeFalse();
    expect(service.canAny([])).toBeTrue();
  });

  it("stays permissive and allows a retry when /me fails", () => {
    service.load();
    http.expectOne(`${environment.authApiUrl}/me`).flush("down", { status: 503, statusText: "Unavailable" });
    expect(service.loaded()).toBeFalse();
    expect(service.can("anything")).toBeTrue();

    service.load();
    http.expectOne(`${environment.authApiUrl}/me`).flush({ permissions: [] });
    expect(service.loaded()).toBeTrue();
    expect(service.can("anything")).toBeFalse();
  });

  it("treats a response without a permission list as not loaded", () => {
    service.load();
    http.expectOne(`${environment.authApiUrl}/me`).flush({});
    expect(service.loaded()).toBeFalse();
  });
});
