import { HttpClient } from "@angular/common/http";
import { Injectable, inject } from "@angular/core";
import { Observable } from "rxjs";
import { environment } from "../../../environments/environment";

/**
 * Base of the signed-in user's own account endpoints (IdentityService AccountRecoveryEndpoints,
 * mapped on the `/api/v1/auth` group next to `GET /sessions`). Adjust here if the backend moves
 * the device endpoints to another group.
 */
export const ACCOUNT_SELF_SERVICE_API_BASE = environment.authApiUrl;

/** Device names are 1..80 characters (server-validated). */
export const ACCOUNT_DEVICE_NAME_MAX_LENGTH = 80;

/** One device the signed-in user has signed in from (`GET devices`). */
export interface AccountDevice {
  id: string;
  name: string;
  browser: string | null;
  os: string | null;
  deviceType: string | null;
  firstSeenAt: string;
  lastSeenAt: string;
  lastIpMasked: string | null;
  approximateLocation: string | null;
  trusted: boolean;
  isCurrent: boolean;
  activeSessions: number;
}

/** A pending "is this you?" sign-in approval (`GET sign-in-prompts`). */
export interface SignInPrompt {
  id: string;
  createdAt: string;
  expiresAt: string;
  browser: string | null;
  os: string | null;
  deviceName: string | null;
  approximateLocation: string | null;
  lastIpMasked: string | null;
  /** Three candidate numbers; the sign-in screen shows one of them. */
  choices: number[];
}

export interface SignInPromptApproval {
  approved: boolean;
}

/** errorCode of the 409 returned when the picked number is not the one shown on the sign-in screen. */
export const SIGN_IN_PROMPT_MISMATCH = "sign_in_prompt_mismatch";
/** errorCode of the 409 returned when the prompt was already answered on another device. */
export const SIGN_IN_PROMPT_CLOSED = "sign_in_prompt_closed";

@Injectable({ providedIn: "root" })
export class AccountDevicesApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = ACCOUNT_SELF_SERVICE_API_BASE;

  getDevices(): Observable<AccountDevice[]> {
    return this.http.get<AccountDevice[]>(`${this.baseUrl}/devices`);
  }

  renameDevice(id: string, name: string): Observable<void> {
    return this.http.put<void>(`${this.baseUrl}/devices/${encodeURIComponent(id)}`, { name });
  }

  /** Signs the device out remotely and drops its trust. */
  signOutDevice(id: string): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/devices/${encodeURIComponent(id)}/sign-out`, null);
  }

  forgetDevice(id: string): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/devices/${encodeURIComponent(id)}`);
  }

  getSignInPrompts(): Observable<SignInPrompt[]> {
    return this.http.get<SignInPrompt[]>(`${this.baseUrl}/sign-in-prompts`);
  }

  /** 409 `sign_in_prompt_mismatch` when the number is wrong (the sign-in is then blocked). */
  approveSignInPrompt(id: string, number: number): Observable<SignInPromptApproval> {
    return this.http.post<SignInPromptApproval>(
      `${this.baseUrl}/sign-in-prompts/${encodeURIComponent(id)}/approve`,
      { number },
    );
  }

  denySignInPrompt(id: string): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/sign-in-prompts/${encodeURIComponent(id)}/deny`, null);
  }
}
