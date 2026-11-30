import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { TestBed } from "@angular/core/testing";
import { environment } from "../../../environments/environment";
import {
  ACCOUNT_SELF_SERVICE_API_BASE,
  AccountDevice,
  AccountDevicesApiService,
  SignInPrompt,
} from "./account-devices-api.service";

describe("AccountDevicesApiService", () => {
  let service: AccountDevicesApiService;
  let http: HttpTestingController;
  const base = `${environment.authApiUrl}`;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), AccountDevicesApiService],
    });
    service = TestBed.inject(AccountDevicesApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it("uses the account group next to GET /sessions", () => {
    expect(ACCOUNT_SELF_SERVICE_API_BASE).toBe(base);
  });

  it("lists the signed-in user's devices", () => {
    const body: AccountDevice[] = [];
    let result: AccountDevice[] | undefined;
    service.getDevices().subscribe((value) => (result = value));

    const request = http.expectOne(`${base}/devices`);
    expect(request.request.method).toBe("GET");
    request.flush(body);
    expect(result).toEqual(body);
  });

  it("renames a device with PUT { name } and encodes the id", () => {
    service.renameDevice("a/b", "Laptop").subscribe();

    const request = http.expectOne(`${base}/devices/a%2Fb`);
    expect(request.request.method).toBe("PUT");
    expect(request.request.body).toEqual({ name: "Laptop" });
    request.flush(null, { status: 204, statusText: "No Content" });
  });

  it("signs a device out with POST devices/{id}/sign-out", () => {
    service.signOutDevice("d1").subscribe();

    const request = http.expectOne(`${base}/devices/d1/sign-out`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toBeNull();
    request.flush(null, { status: 204, statusText: "No Content" });
  });

  it("forgets a device with DELETE devices/{id}", () => {
    service.forgetDevice("d1").subscribe();

    const request = http.expectOne(`${base}/devices/d1`);
    expect(request.request.method).toBe("DELETE");
    request.flush(null, { status: 204, statusText: "No Content" });
  });

  it("lists pending sign-in prompts", () => {
    let result: SignInPrompt[] | undefined;
    service.getSignInPrompts().subscribe((value) => (result = value));

    const request = http.expectOne(`${base}/sign-in-prompts`);
    expect(request.request.method).toBe("GET");
    request.flush([]);
    expect(result).toEqual([]);
  });

  it("approves a prompt with POST { number }", () => {
    let approved: boolean | undefined;
    service.approveSignInPrompt("p1", 42).subscribe((value) => (approved = value.approved));

    const request = http.expectOne(`${base}/sign-in-prompts/p1/approve`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toEqual({ number: 42 });
    request.flush({ approved: true });
    expect(approved).toBeTrue();
  });

  it("denies a prompt with POST sign-in-prompts/{id}/deny", () => {
    service.denySignInPrompt("p1").subscribe();

    const request = http.expectOne(`${base}/sign-in-prompts/p1/deny`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toBeNull();
    request.flush(null);
  });
});
