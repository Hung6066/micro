import { HttpErrorResponse } from "@angular/common/http";
import { describeConsoleError, needsFreshSignIn } from "./console-errors";

const t = (_key: string, fallback: string) => fallback;
const problem = (status: number, error: unknown) => new HttpErrorResponse({ status, error });

describe("console errors", () => {
  it("explains the 15-minute step-up of IdentityService instead of a bare 403", () => {
    const denied = problem(403, { errorCode: "assurance_policy_denied", reason: "Fresh step-up authentication required." });
    expect(describeConsoleError(denied, t)).toContain("more than 15 minutes old");
    expect(needsFreshSignIn(denied)).toBeTrue();
    expect(needsFreshSignIn(problem(403, { errorCode: "db_access_grant_inactive" }))).toBeFalse();
  });

  it("uses the gateway message, then the problem detail, then the title, and only then the status", () => {
    expect(describeConsoleError(problem(422, { error: "blocked", message: "DDL is not allowed" }), t)).toBe("DDL is not allowed");
    expect(describeConsoleError(problem(404, { errorCode: "db_access_grant_not_found", detail: "The grant does not exist." }), t)).toBe(
      "The grant does not exist.",
    );
    expect(describeConsoleError(problem(403, { title: "Forbidden" }), t)).toBe("Forbidden");
    expect(describeConsoleError(problem(403, null), t)).toContain("HTTP 403");
    expect(describeConsoleError(problem(0, null), t)).toContain("could not be reached");
  });

  it("names grant states clearly", () => {
    expect(describeConsoleError(problem(403, { errorCode: "db_access_grant_ending" }), t)).toContain("ends in a few seconds");
    expect(describeConsoleError(problem(403, { errorCode: "passkey_step_up_required" }), t)).toContain("passkey");
  });
});
