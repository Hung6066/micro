import { HttpErrorResponse } from "@angular/common/http";

type Translate = (key: string, fallback: string) => string;

interface ErrorBody {
  error?: string;
  message?: string;
  errorCode?: string;
  detail?: string;
  title?: string;
  reason?: string;
}

/** True when IdentityService wants a fresh sign-in (15-minute step-up of admin actions, or a passkey). */
export function needsFreshSignIn(error: HttpErrorResponse): boolean {
  const code = (error.error as ErrorBody | null)?.errorCode;
  return code === "assurance_policy_denied" || code === "step_up_required" || code === "passkey_step_up_required" ||
    code === "db_access_mfa_session_required";
}

/**
 * The message to show for a failed console call: the gateway's message, IdentityService's problem detail, a
 * plain explanation of the sign-in rules, and only as a last resort the HTTP status.
 */
export function describeConsoleError(error: HttpErrorResponse, t: Translate): string {
  const body = (error.error ?? null) as ErrorBody | null;
  switch (body?.errorCode) {
    case "assurance_policy_denied":
    case "step_up_required":
      return t(
        "admin.dbAccessFreshSignIn",
        "Your sign-in is more than 15 minutes old and IdentityService asks for a fresh one for this action. Sign out, sign in again (passkey or MFA), then retry; your tabs are kept until you leave the page.",
      );
    case "passkey_step_up_required":
      return t("admin.dbAccessPasskeyStepUp", "This database needs a passkey sign-in within the last 15 minutes.");
    case "db_access_grant_ending":
      return t("admin.dbAccessGrantEnding", "The grant ends in a few seconds; request a new one to keep working.");
    case "db_access_grant_inactive":
      return t("admin.dbAccessGrantInactive", "This grant is not active any more.");
  }
  if (body?.message) return body.message;
  if (body?.detail) return body.detail;
  if (body?.title) return body.title;
  if (error.status === 0) return t("admin.dbAccessOffline", "IdentityService could not be reached.");
  return `${t("admin.dbAccessFailed", "The database access request failed.")} (HTTP ${error.status})`;
}
