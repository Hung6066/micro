import { HttpErrorResponse } from "@angular/common/http";
import {
  classifySignInPromptError,
  formatSignInPromptCountdown,
  isSignInPromptPush,
  pendingSignInPrompts,
} from "./sign-in-prompt.util";
import { MobileSignInPrompt } from "./services/sign-in-prompts-api.service";

function http(status: number, errorCode?: string): HttpErrorResponse {
  return new HttpErrorResponse({ status, error: errorCode ? { errorCode } : null });
}

function prompt(id: string, createdAt: string, expiresAt: string): MobileSignInPrompt {
  return { id, createdAt, expiresAt, choices: [12, 47, 85] };
}

describe("sign-in prompt helpers", () => {
  describe("isSignInPromptPush", () => {
    it("recognises the IdentityService push by its Vietnamese title", () => {
      expect(isSignInPromptPush({ title: "Có phải bạn đang đăng nhập?", data: {} })).toBeTrue();
    });

    it("recognises the English title and a typed data payload", () => {
      expect(isSignInPromptPush({ title: "Is this you signing in?" })).toBeTrue();
      expect(isSignInPromptPush({ title: "His.Hope", data: { type: "sign_in_prompt" } })).toBeTrue();
    });

    it("ignores other pushes", () => {
      expect(isSignInPromptPush({ title: "Đăng nhập mới vào tài khoản", data: {} })).toBeFalse();
      expect(isSignInPromptPush({ title: null })).toBeFalse();
      expect(isSignInPromptPush(undefined)).toBeFalse();
    });
  });

  describe("classifySignInPromptError", () => {
    it("treats a 409 mismatch (or a bare 409) on approve as a blocked sign-in", () => {
      expect(classifySignInPromptError(http(409, "sign_in_prompt_mismatch"), "approve")).toBe("mismatch");
      expect(classifySignInPromptError(http(409), "approve")).toBe("mismatch");
    });

    it("treats an already answered, missing or gone prompt as expired", () => {
      expect(classifySignInPromptError(http(409, "sign_in_prompt_closed"), "approve")).toBe("expired");
      expect(classifySignInPromptError(http(404), "approve")).toBe("expired");
      expect(classifySignInPromptError(http(410), "deny")).toBe("expired");
      expect(classifySignInPromptError(http(409, "sign_in_prompt_closed"), "deny")).toBe("expired");
    });

    it("reports a device that is not trusted", () => {
      expect(classifySignInPromptError(http(403, "trusted_device_required"), "approve")).toBe("untrusted");
      expect(classifySignInPromptError(http(403, "trusted_device_required"), "deny")).toBe("untrusted");
    });

    it("leaves other failures retryable", () => {
      expect(classifySignInPromptError(http(500), "approve")).toBe("failed");
      expect(classifySignInPromptError(http(0), "deny")).toBe("failed");
      expect(classifySignInPromptError(http(403), "approve")).toBe("failed");
      expect(classifySignInPromptError(new Error("boom"), "approve")).toBe("failed");
    });
  });

  it("keeps open, unanswered prompts oldest first", () => {
    const now = Date.parse("2026-11-30T10:00:00Z");
    const prompts = [
      prompt("newer", "2026-11-30T09:59:30Z", "2026-11-30T10:01:30Z"),
      prompt("expired", "2026-11-30T09:57:00Z", "2026-11-30T09:59:00Z"),
      prompt("older", "2026-11-30T09:59:00Z", "2026-11-30T10:01:00Z"),
      prompt("answered", "2026-11-30T09:58:00Z", "2026-11-30T10:02:00Z"),
    ];

    expect(pendingSignInPrompts(prompts, now, new Set(["answered"])).map((item) => item.id)).toEqual([
      "older",
      "newer",
    ]);
  });

  it("formats the countdown as m:ss and stops at zero", () => {
    const now = Date.parse("2026-11-30T10:00:00Z");
    expect(formatSignInPromptCountdown("2026-11-30T10:01:05Z", now)).toBe("1:05");
    expect(formatSignInPromptCountdown("2026-11-30T10:00:09.200Z", now)).toBe("0:10");
    expect(formatSignInPromptCountdown("2026-11-30T09:59:00Z", now)).toBe("0:00");
    expect(formatSignInPromptCountdown("not a date", now)).toBe("0:00");
  });
});
