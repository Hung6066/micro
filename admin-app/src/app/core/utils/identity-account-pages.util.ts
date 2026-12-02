import { environment } from "../../../environments/environment";

/** Self-service "Account security" page served by IdentityService (the OIDC authority). */
export const IDENTITY_ACCOUNT_SECURITY_PATH = "/Account/Security";

/**
 * Absolute URL of the IdentityService account security page (MFA, passkeys, recovery codes,
 * sessions, password). The admin app knows IdentityService as its OIDC authority.
 */
export function identityAccountSecurityUrl(
  authority: string = environment.oidc.authority,
): string {
  return `${authority.replace(/\/+$/, "")}${IDENTITY_ACCOUNT_SECURITY_PATH}`;
}
