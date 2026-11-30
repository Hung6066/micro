import { Injectable, inject } from "@angular/core";
import { Router } from "@angular/router";
import { OidcSecurityService } from "angular-auth-oidc-client";
import { firstValueFrom } from "rxjs";
import { MobileSignInPromptsApiService } from "./services/sign-in-prompts-api.service";
import {
  PushNotificationLike,
  SIGN_IN_PROMPT_ROUTE,
  isSignInPromptPush,
  pendingSignInPrompts,
} from "./sign-in-prompt.util";

/**
 * Brings the user to the "Is this you signing in?" screen: when its push is tapped, when it
 * arrives while the app is open, when the app resumes, and once after sign-in.
 */
@Injectable({ providedIn: "root" })
export class MobileSignInPromptLauncher {
  private readonly router = inject(Router);
  private readonly oidc = inject(OidcSecurityService);
  private readonly api = inject(MobileSignInPromptsApiService);
  private checking: Promise<boolean> | null = null;

  /** A tapped push: true when it was a sign-in prompt and the screen was opened. */
  handlePushTapped(notification: PushNotificationLike | null | undefined): boolean {
    if (!isSignInPromptPush(notification)) return false;
    void this.open();
    return true;
  }

  /** A push received in the foreground: true when it was a sign-in prompt (no banner needed). */
  handlePushReceived(notification: PushNotificationLike | null | undefined): boolean {
    if (!isSignInPromptPush(notification)) return false;
    void this.checkAndOpen();
    return true;
  }

  /**
   * Opens the screen when this signed-in, trusted device has an unexpired prompt waiting.
   * Never throws; resolves true when it navigated.
   */
  checkAndOpen(): Promise<boolean> {
    this.checking ??= this.check().finally(() => (this.checking = null));
    return this.checking;
  }

  private async check(): Promise<boolean> {
    if (this.isOnScreen()) return false;
    try {
      // Signed out: do not call the API (a 401 would raise the session-expired dialog).
      if (!(await firstValueFrom(this.oidc.isAuthenticated$)).isAuthenticated) return false;
      const prompts = await firstValueFrom(this.api.getPrompts());
      if (!pendingSignInPrompts(prompts ?? [], Date.now()).length || this.isOnScreen()) return false;
      return await this.open();
    } catch {
      return false;
    }
  }

  private async open(): Promise<boolean> {
    if (this.isOnScreen()) return false;
    try {
      return await this.router.navigateByUrl(SIGN_IN_PROMPT_ROUTE);
    } catch {
      return false;
    }
  }

  private isOnScreen(): boolean {
    return this.router.url.split(/[?#]/)[0] === SIGN_IN_PROMPT_ROUTE;
  }
}
