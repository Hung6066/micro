import { AuthorizationChangeRequest } from "../../core/contracts/admin.contracts";
import { authorizationChangeApplyPath } from "../../core/services/access-governance-api.service";

/**
 * What the Apply column shows for an authorization change request.
 * - `apply`: approved, unexpired, not yet executed, and the viewer approved it.
 * - `not-approver`: only the administrator who approved it may execute it.
 * - `expired`: the approval window closed before execution.
 * - `executed`: already applied (a request is single use).
 * - `unsupported`: an action this client does not know how to execute.
 * - `none`: nothing to apply (pending, rejected, ...).
 */
export type AuthorizationChangeApplyState =
  | "apply"
  | "not-approver"
  | "expired"
  | "executed"
  | "unsupported"
  | "none";

/** Mirrors the backend rule: the approver executes, once, before expiry. */
export function authorizationChangeApplyState(
  request: AuthorizationChangeRequest,
  currentUserId: string | null | undefined,
  now: Date = new Date(),
): AuthorizationChangeApplyState {
  if (request.status === "executed" || request.executedAt) return "executed";
  if (request.status !== "approved") return "none";
  if (new Date(request.expiresAt).getTime() <= now.getTime()) return "expired";
  if (!authorizationChangeApplyPath(request)) return "unsupported";
  if (
    !currentUserId ||
    !request.approvedBy ||
    request.approvedBy.toLowerCase() !== currentUserId.toLowerCase()
  )
    return "not-approver";
  return "apply";
}
