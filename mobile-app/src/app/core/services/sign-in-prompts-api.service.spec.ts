import { TestBed } from "@angular/core/testing";
import { provideHttpClient } from "@angular/common/http";
import { HttpTestingController, provideHttpClientTesting } from "@angular/common/http/testing";
import { environment } from "../../../environments/environment";
import { MobileSignInPromptsApiService } from "./sign-in-prompts-api.service";

describe("MobileSignInPromptsApiService", () => {
  const base = `${environment.adminApiUrl.replace(/\/admin$/, "/auth")}/sign-in-prompts`;
  let api: MobileSignInPromptsApiService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(MobileSignInPromptsApiService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it("lists the pending prompts on the auth API", () => {
    expect(base).toContain("/auth/sign-in-prompts");
    api.getPrompts().subscribe();
    const request = http.expectOne(base);
    expect(request.request.method).toBe("GET");
    request.flush([]);
  });

  it("approves with the picked number", () => {
    api.approve("a/b", 47).subscribe();
    const request = http.expectOne(`${base}/a%2Fb/approve`);
    expect(request.request.method).toBe("POST");
    expect(request.request.body).toEqual({ number: 47 });
    request.flush({ approved: true });
  });

  it("denies the prompt", () => {
    api.deny("p1").subscribe();
    const request = http.expectOne(`${base}/p1/deny`);
    expect(request.request.method).toBe("POST");
    request.flush(null);
  });
});
