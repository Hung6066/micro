import { HttpErrorResponse } from "@angular/common/http";
import {
  MobileSignInPrompt,
  SIGN_IN_PROMPT_CLOSED,
  SIGN_IN_PROMPT_MISMATCH,
  SIGN_IN_PROMPT_TRUSTED_DEVICE_REQUIRED,
} from "./services/sign-in-prompts-api.service";

/** In-app route of the "Is this you signing in?" screen. */
export const SIGN_IN_PROMPT_ROUTE = "/admin/sign-in-prompts";

/** Poll interval while the screen is visible. */
export const SIGN_IN_PROMPT_POLL_MS = 5_000;

/**
 * Push titles the IdentityService uses for a pending sign-in prompt. The push carries no data
 * payload today, so the title identifies it; `data.type` is honoured too if the backend adds one.
 */
const SIGN_IN_PROMPT_PUSH_TITLES = new Set(["có phải bạn đang đăng nhập?", "is this you signing in?"]);
const SIGN_IN_PROMPT_PUSH_TYPES = new Set(["sign_in_prompt", "sign-in-prompt", "signInPrompt"]);

export interface PushNotificationLike {
  title?: string | null;
  data?: unknown;
}

export function isSignInPromptPush(notification: PushNotificationLike | null | undefined): boolean {
  if (!notification) return false;
  const data = notification.data;
  if (data && typeof data === "object") {
    const type = (data as Record<string, unknown>)["type"];
    if (typeof type === "string" && SIGN_IN_PROMPT_PUSH_TYPES.has(type)) return true;
  }
  const title = notification.title?.trim().toLowerCase();
  return !!title && SIGN_IN_PROMPT_PUSH_TITLES.has(title);
}

/** What an approve/deny failure means for the user. */
export type SignInPromptFailure = "mismatch" | "expired" | "untrusted" | "failed";

export function classifySignInPromptError(error: unknown, action: "approve" | "deny"): SignInPromptFailure {
  if (!(error instanceof HttpErrorResponse)) return "failed";
  const code = (error.error as { errorCode?: string } | null)?.errorCode;
  if (error.status === 409) {
    if (code === SIGN_IN_PROMPT_CLOSED) return "expired";
    if (action === "approve" && (!code || code === SIGN_IN_PROMPT_MISMATCH)) return "mismatch";
    return action === "deny" ? "expired" : "failed";
  }
  if (error.status === 404 || error.status === 410) return "expired";
  if (error.status === 403 && code === SIGN_IN_PROMPT_TRUSTED_DEVICE_REQUIRED) return "untrusted";
  return "failed";
}

/** Prompts still open at `now`, minus the answered ones, oldest first. */
export function pendingSignInPrompts(
  prompts: readonly MobileSignInPrompt[],
  now: number,
  answered: ReadonlySet<string> = new Set(),
): MobileSignInPrompt[] {
  return prompts
    .filter((prompt) => !answered.has(prompt.id) && Date.parse(prompt.expiresAt) > now)
    .sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
}

/** Remaining time as m:ss ("0:00" once expired). */
export function formatSignInPromptCountdown(expiresAt: string, now: number): string {
  const remaining = Math.max(0, Math.ceil((Date.parse(expiresAt) - now) / 1000));
  if (Number.isNaN(remaining)) return "0:00";
  const minutes = Math.floor(remaining / 60);
  const seconds = remaining % 60;
  return `${minutes}:${seconds.toString().padStart(2, "0")}`;
}
