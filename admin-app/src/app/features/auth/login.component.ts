import { Component, OnDestroy, OnInit, inject } from "@angular/core";
import { CommonModule } from "@angular/common";
import { ActivatedRoute, Router } from "@angular/router";
import { Subject, timer } from "rxjs";
import { finalize, takeUntil } from "rxjs/operators";
import { MatCardModule } from "@angular/material/card";
import { MatButtonModule } from "@angular/material/button";
import { MatProgressSpinnerModule } from "@angular/material/progress-spinner";
import { MatIconModule } from "@angular/material/icon";
import { AuthService } from "../../core/services/auth.service";
import {
  createHisHopeAdaptiveMfaState,
  HisHopeMfaMethod,
} from "@his-hope/frontend-foundation";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";

import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
@Component({
  selector: "app-login",
  standalone: true,
  imports: [
    HisHopeActionButtonComponent,
    CommonModule,
    MatCardModule,
    MatButtonModule,
    MatProgressSpinnerModule,
    MatIconModule,
    HisHopeTranslatePipe,
  ],
  template: `
    <div class="login-container">
      <mat-card class="login-card">
        <mat-card-content>
          <div class="login-header">
            <div class="logo">Nacoms</div>
            <h2>{{ "admin.adminLogin" | hhTranslate }}</h2>
            <p class="subtitle">{{ "admin.signInManageOidc" | hhTranslate }}</p>
          </div>
          @if (accessDenied) {
            <p class="access-denied" role="alert">
              {{
                "admin.portalAccessDenied"
                  | hhTranslate
                    : "This account is signed in but is not allowed to use the admin console (it is not a member of its tenant). Sign in with another account, or ask an administrator to add the tenant."
              }}
            </p>
          }
          <div class="login-buttons">
            <hh-action-button
              [disabled]="checkingAuth"
              (pressed)="startLogin()"
              kind="primary"
              icon="login"
              [label]="'admin.signInHisHope' | hhTranslate"
            />
          </div>
        </mat-card-content>
      </mat-card>
    </div>
  `,
  styles: [
    `
      .login-container {
        display: flex;
        justify-content: center;
        align-items: center;
        min-height: 100vh;
        background: var(--bg-warm);
        padding: var(--space-2xl);
      }
      .login-card {
        max-width: 400px;
        width: 100%;
      }
      .login-header {
        text-align: center;
        margin-bottom: var(--space-3xl);
      }
      .logo {
        font-size: var(--font-size-label);
        font-weight: 700;
        letter-spacing: 0.08em;
        text-transform: uppercase;
        color: var(--text-secondary);
        margin-bottom: var(--space-sm);
      }
      .login-header h2 {
        font-size: var(--font-size-title);
        line-height: 1.25;
        font-weight: 700;
        color: var(--text-primary);
        margin: 0 0 var(--space-2xs);
        letter-spacing: 0;
      }
      .subtitle {
        font-size: var(--font-size-body);
        color: var(--text-secondary);
        margin: 0;
      }
      .login-buttons {
        display: flex;
        flex-direction: column;
        gap: var(--space-md);
      }
      .full-width {
        width: 100%;
        min-height: var(--button-height, 40px);
        font-size: var(--button-font-size, 14px);
        font-weight: var(--button-font-weight, 600);
        letter-spacing: 0;
        display: flex;
        align-items: center;
        justify-content: center;
        gap: var(--space-sm);
      }
      .access-denied {
        margin: 0 0 var(--space-md);
        color: var(--color-danger, var(--mat-sys-error));
        text-align: center;
      }
      .btn-spinner {
        display: inline-block;
        margin: 0 auto;
      }
    `,
  ],
})
export class LoginComponent implements OnInit, OnDestroy {
  private readonly authService = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroy$ = new Subject<void>();
  readonly adaptiveMfaState = createHisHopeAdaptiveMfaState({
    availableMethods: ["passkey", "mobileApproval", "totp"],
  });
  checkingAuth = true;
  accessDenied = false;

  ngOnInit(): void {
    this.authService.portalAccessDenied$
      .pipe(takeUntil(this.destroy$))
      .subscribe((denied) => {
        this.accessDenied = denied;
        if (denied) this.checkingAuth = false;
      });

    this.authService.isAuthenticated$
      .pipe(takeUntil(this.destroy$))
      .subscribe((isAuth) => {
        this.checkingAuth = false;
        if (isAuth) {
          const returnUrl = this.requestedReturnUrl;
          void this.router.navigateByUrl(
            returnUrl && returnUrl.startsWith("/") ? returnUrl : "/clients",
          );
        }
      });

    this.authService
      .checkAuth()
      .pipe(
        takeUntil(this.destroy$),
        finalize(() => {
          this.checkingAuth = false;
        }),
      )
      .subscribe();

    timer(0, 3000)
      .pipe(takeUntil(this.destroy$))
      .subscribe(() => {
        this.authService
          .trySsoLogin(this.requestedReturnUrl)
          .pipe(takeUntil(this.destroy$))
          .subscribe();
      });
  }

  get initiatingMethodIcon(): string {
    return this.adaptiveMfaState.preferredMethod
      ? this.methodIcon(this.adaptiveMfaState.preferredMethod)
      : "login";
  }

  startLogin(): void {
    this.authService.login(this.requestedReturnUrl);
  }

  private get requestedReturnUrl(): string | undefined {
    return this.route.snapshot.queryParamMap.get("returnUrl") ?? undefined;
  }

  private methodIcon(method: HisHopeMfaMethod): string {
    switch (method) {
      case "passkey":
        return "fingerprint";
      case "mobileApproval":
        return "smartphone";
      case "totp":
        return "shield";
    }

    return "login";
  }

  ngOnDestroy(): void {
    this.destroy$.next();
    this.destroy$.complete();
  }
}
