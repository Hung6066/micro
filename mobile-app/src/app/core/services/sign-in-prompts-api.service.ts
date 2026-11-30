import { Injectable, inject } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import { Observable } from "rxjs";
import { environment } from "../../../environments/environment";

/** A pending "Is this you signing in?" request for the signed-in user. */
export interface MobileSignInPrompt {
  id: string;
  createdAt: string;
  expiresAt: string;
  browser?: string | null;
  os?: string | null;
  deviceName?: string | null;
  approximateLocation?: string | null;
  lastIpMasked?: string | null;
  /** The three numbers to pick from; one of them is shown on the sign-in screen. */
  choices: number[];
}

/** 409: the picked number was wrong, the sign-in has been blocked. */
export const SIGN_IN_PROMPT_MISMATCH = "sign_in_prompt_mismatch";
/** 409: the prompt was already answered. */
export const SIGN_IN_PROMPT_CLOSED = "sign_in_prompt_closed";
/** 403: only a trusted device may answer prompts. */
export const SIGN_IN_PROMPT_TRUSTED_DEVICE_REQUIRED = "trusted_device_required";

/**
 * Number-matching sign-in approval on the IdentityService auth API. The list is empty unless this
 * device is trusted; every call goes through the app's normal authenticated (DPoP) HTTP client.
 */
@Injectable({ providedIn: "root" })
export class MobileSignInPromptsApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.adminApiUrl.replace(/\/admin$/, "/auth")}/sign-in-prompts`;

  getPrompts(): Observable<MobileSignInPrompt[]> {
    return this.http.get<MobileSignInPrompt[]>(this.baseUrl);
  }

  approve(id: string, number: number): Observable<{ approved: boolean }> {
    return this.http.post<{ approved: boolean }>(
      `${this.baseUrl}/${encodeURIComponent(id)}/approve`,
      { number },
    );
  }

  deny(id: string): Observable<void> {
    return this.http.post<void>(`${this.baseUrl}/${encodeURIComponent(id)}/deny`, {});
  }
}
