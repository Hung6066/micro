import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import { DomSanitizer, SafeUrl } from "@angular/platform-browser";
import { FormsModule } from "@angular/forms";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { AuthService } from "../../core/services/auth.service";
import { environment } from "../../../environments/environment";

interface MfaStatus { enabled: boolean; recoveryCodesRemaining: number }
interface MfaEnrollment { secretKey: string; qrCodeUri: string; recoveryCodes: string[] }

/**
 * Two-step sign-in with an authenticator app (TOTP) through IdentityService. Company admins need it
 * before they manage members. Confirming the code ends existing sessions, so the person signs in again.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        <h1>{{ 'buyer.security.title' | hhTranslate }}</h1>
        @if (error()) { <p class="state--error" role="alert">{{ error() | hhTranslate }}</p> }
        @if (done()) {
          <p role="status">{{ 'buyer.security.done' | hhTranslate }}</p>
          <button type="button" class="fx-btn-primary" (click)="signInAgain()">{{ 'buyer.activate.signIn' | hhTranslate }}</button>
        } @else if (status(); as s) {
          @if (s.enabled) {
            <p class="fx-card block">{{ 'buyer.security.enabled' | hhTranslate }} ({{ s.recoveryCodesRemaining }} {{ 'buyer.security.codesLeft' | hhTranslate }})</p>
          } @else if (enrollment(); as e) {
            <article class="fx-card block">
              <ol>
                <li>{{ 'buyer.security.step1' | hhTranslate }}
                  <p><a [href]="appLink(e.qrCodeUri)">{{ 'buyer.security.openApp' | hhTranslate }}</a></p>
                  <p>{{ 'buyer.security.manualKey' | hhTranslate }} <code>{{ grouped(e.secretKey) }}</code></p>
                </li>
                <li>{{ 'buyer.security.step2' | hhTranslate }}
                  <ul class="codes">@for (c of e.recoveryCodes; track c) { <li><code>{{ c }}</code></li> }</ul>
                </li>
                <li>{{ 'buyer.security.step3' | hhTranslate }}
                  <form class="verify" (ngSubmit)="verify()">
                    <input name="code" [(ngModel)]="code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [attr.aria-label]="'buyer.security.code' | hhTranslate" [placeholder]="'buyer.security.code' | hhTranslate" />
                    <button type="submit" class="fx-btn-primary" [disabled]="busy() || code.trim().length !== 6">{{ 'buyer.security.confirm' | hhTranslate }}</button>
                  </form>
                </li>
              </ol>
            </article>
          } @else {
            <p>{{ 'buyer.security.intro' | hhTranslate }}</p>
            <button type="button" class="fx-btn-primary" [disabled]="busy()" (click)="enroll()">{{ 'buyer.security.start' | hhTranslate }}</button>
          }
        }
      </div>
    </section>
  `,
  styles: [`
    .block { padding: 1.25rem; }
    code { font-size: 1rem; letter-spacing: 0.05em; }
    .codes { columns: 2; padding-left: 1rem; }
    .verify { display: flex; gap: 0.5rem; margin-top: 0.5rem; }
    .verify input { font: inherit; padding: 0.5rem; width: 8rem; border: 1px solid var(--border-default); border-radius: var(--radius-control, 0.5rem); }
  `],
})
export class SecurityPageComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly errors = inject(ApiErrorMessageService);
  readonly status = signal<MfaStatus | null>(null);
  readonly enrollment = signal<MfaEnrollment | null>(null);
  readonly busy = signal(false);
  readonly done = signal(false);
  readonly error = signal("");
  code = "";

  ngOnInit(): void {
    this.http.get<MfaStatus>(`${environment.authApiUrl}/mfa/status`).subscribe({
      next: (s) => this.status.set(s),
      error: (e) => this.error.set(this.errors.message(e, "buyer.security.failed")),
    });
  }

  enroll(): void {
    this.busy.set(true);
    this.http.post<MfaEnrollment>(`${environment.authApiUrl}/mfa/enroll`, {}).subscribe({
      next: (e) => { this.enrollment.set(e); this.busy.set(false); },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.security.failed")); this.busy.set(false); },
    });
  }

  verify(): void {
    this.busy.set(true);
    this.error.set("");
    this.http.post(`${environment.authApiUrl}/mfa/verify`, { code: this.code.trim() }).subscribe({
      next: () => { this.done.set(true); this.busy.set(false); },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.security.badCode")); this.busy.set(false); },
    });
  }

  private readonly sanitizer = inject(DomSanitizer);

  /** Angular blocks unknown URL schemes; allow only the otpauth:// link IdentityService returns. */
  appLink(uri: string): SafeUrl | string {
    return uri.startsWith("otpauth://") ? this.sanitizer.bypassSecurityTrustUrl(uri) : "";
  }

  grouped(secret: string): string {
    return secret.replace(/(.{4})/g, "$1 ").trim();
  }

  /** Confirming MFA revokes the current session: sign in again (now with the authenticator code). */
  signInAgain(): void {
    this.auth.logout();
  }
}
