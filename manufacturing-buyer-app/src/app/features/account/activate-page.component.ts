import { ChangeDetectionStrategy, Component, inject, signal } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import { ActivatedRoute } from "@angular/router";
import { FormsModule } from "@angular/forms";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { AuthService } from "../../core/services/auth.service";
import { environment } from "../../../environments/environment";

/**
 * First password for an invited buyer account. The link in the invitation e-mail carries the e-mail and a
 * one-time token from IdentityService; using it also confirms the e-mail address.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        <h1>{{ 'buyer.activate.title' | hhTranslate }}</h1>
        @if (done()) {
          <p class="state" role="status">{{ 'buyer.activate.done' | hhTranslate }}</p>
          <button type="button" class="fx-btn-primary" (click)="signIn()">{{ 'buyer.activate.signIn' | hhTranslate }}</button>
        } @else if (!email || !token) {
          <p class="state state--error" role="alert">{{ 'buyer.activate.badLink' | hhTranslate }}</p>
        } @else {
          <p>{{ 'buyer.activate.intro' | hhTranslate }} <strong>{{ email }}</strong></p>
          <form class="fx-card form" (ngSubmit)="submit()">
            <label>{{ 'buyer.activate.password' | hhTranslate }}
              <input type="password" name="password" [(ngModel)]="password" autocomplete="new-password" minlength="14" required />
            </label>
            <label>{{ 'buyer.activate.confirm' | hhTranslate }}
              <input type="password" name="confirm" [(ngModel)]="confirm" autocomplete="new-password" required />
            </label>
            <small>{{ 'buyer.activate.policy' | hhTranslate }}</small>
            @if (error()) { <p class="state--error" role="alert">{{ error() | hhTranslate }}</p> }
            <button type="submit" class="fx-btn-primary" [disabled]="busy()">{{ 'buyer.activate.submit' | hhTranslate }}</button>
          </form>
        }
      </div>
    </section>
  `,
  styles: [`
    .form { display: grid; gap: 0.75rem; padding: 1.25rem; max-width: 28rem; }
    label { display: grid; gap: 0.25rem; }
    input { font: inherit; padding: 0.5rem; border: 1px solid var(--border-default); border-radius: var(--radius-control, 0.5rem); }
    small { color: var(--text-secondary); }
    .state { padding: 1rem 0; }
  `],
})
export class ActivatePageComponent {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;

  readonly email = this.query.get("email") ?? "";
  readonly token = this.query.get("token") ?? "";
  readonly busy = signal(false);
  readonly done = signal(false);
  readonly error = signal("");
  password = "";
  confirm = "";

  submit(): void {
    if (this.password.length < 14) { this.error.set("buyer.activate.tooShort"); return; }
    if (this.password !== this.confirm) { this.error.set("buyer.activate.mismatch"); return; }
    this.busy.set(true);
    this.error.set("");
    this.http.post(`${environment.authApiUrl}/reset-password`, { email: this.email, token: this.token, newPassword: this.password }).subscribe({
      next: () => { this.done.set(true); this.busy.set(false); },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.activate.failed")); this.busy.set(false); },
    });
  }

  signIn(): void {
    this.auth.login("/home");
  }
}
