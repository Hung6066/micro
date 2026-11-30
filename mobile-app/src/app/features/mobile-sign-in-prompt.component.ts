import { Component, DestroyRef, OnInit, computed, inject, signal } from "@angular/core";
import { DOCUMENT } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Subscription } from "rxjs";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeMobileIconComponent,
  HisHopeStateComponent,
  HisHopeToolbarComponent,
} from "@his-hope/frontend-foundation/ui";
import {
  MobileSignInPrompt,
  MobileSignInPromptsApiService,
} from "../core/services/sign-in-prompts-api.service";
import {
  SIGN_IN_PROMPT_POLL_MS,
  classifySignInPromptError,
  formatSignInPromptCountdown,
  pendingSignInPrompts,
} from "../core/sign-in-prompt.util";

export type SignInPromptOutcome = "approved" | "mismatch" | "denied" | "expired" | "untrusted";

/**
 * "Có phải bạn đang đăng nhập?" — number matching for a sign-in on another device. Polls the
 * pending prompts every 5 s only while the screen is visible, shows the oldest one with its
 * countdown and three numbers, and reports approved / mismatch / denied / expired outcomes.
 */
@Component({
  standalone: true,
  imports: [HisHopeMobileIconComponent, HisHopeStateComponent, HisHopeToolbarComponent, HisHopeTranslatePipe],
  template: `
    <section class="mobile-page">
      <hh-toolbar [label]="'account.signInPrompt.menu' | hhTranslate: 'Sign-in requests'"
        ><span hhToolbarTitle>{{ "account.signInPrompt.menu" | hhTranslate: "Sign-in requests" }}</span
        ><button
          hh-toolbar-actions
          class="hh-button hh-button--secondary"
          type="button"
          [disabled]="loading() || busy()"
          (click)="refresh()"
        >
          <hh-mobile-icon name="refresh" size="small" />{{
            "account.signInPrompt.checkAgain" | hhTranslate: "Check again"
          }}
        </button></hh-toolbar
      >

      @if (outcome(); as result) {
        <section
          class="prompt-card prompt-outcome"
          [class.prompt-outcome--success]="result === 'approved'"
          role="alert"
          aria-labelledby="sign-in-outcome-title"
        >
          <span class="prompt-outcome__icon"
            ><hh-mobile-icon [name]="result === 'approved' ? 'verified' : 'error'" size="large"
          /></span>
          <h1 id="sign-in-outcome-title">{{ outcomeTitle(result) }}</h1>
          <p>{{ outcomeMessage(result) }}</p>
          <button type="button" class="hh-button hh-button--primary" (click)="closeOutcome()">
            {{ "account.signInPrompt.done" | hhTranslate: "Done" }}
          </button>
        </section>
      } @else if (active(); as prompt) {
        <section class="prompt-card" aria-labelledby="sign-in-prompt-title" [attr.aria-busy]="busy()">
          <span class="prompt-card__icon"><hh-mobile-icon name="security" size="large" /></span>
          <h1 id="sign-in-prompt-title">
            {{ "account.signInPrompt.title" | hhTranslate: "Is this you signing in?" }}
          </h1>
          <p>
            {{
              "account.signInPrompt.message"
                | hhTranslate: "Someone is signing in to your account. Approve only if it is you."
            }}
          </p>
          <dl class="prompt-details">
            <div>
              <dt>{{ "account.signInPrompt.device" | hhTranslate: "Device" }}</dt>
              <dd>{{ deviceText(prompt) }}</dd>
            </div>
            <div>
              <dt>{{ "account.signInPrompt.location" | hhTranslate: "Approximate location" }}</dt>
              <dd>{{ prompt.approximateLocation || ("account.devices.unknown" | hhTranslate: "Unknown") }}</dd>
            </div>
            <div>
              <dt>{{ "account.signInPrompt.ip" | hhTranslate: "IP address" }}</dt>
              <dd>{{ prompt.lastIpMasked || "-" }}</dd>
            </div>
            <div>
              <dt>{{ "account.signInPrompt.time" | hhTranslate: "Time" }}</dt>
              <dd>
                <time [dateTime]="prompt.createdAt">{{ i18n.formatDateTime(prompt.createdAt) }}</time>
              </dd>
            </div>
          </dl>
          <p class="prompt-countdown">
            {{ "account.signInPrompt.expiresIn" | hhTranslate: "Expires in" }}
            <strong>{{ countdown() }}</strong>
          </p>
          <p class="prompt-instruction" id="sign-in-prompt-choices">
            {{ "account.signInPrompt.pickNumber" | hhTranslate: "Pick the number shown on the sign-in screen" }}
          </p>
          <div class="prompt-choices" role="group" aria-labelledby="sign-in-prompt-choices">
            @for (choice of prompt.choices; track $index) {
              <button type="button" class="prompt-choice" [disabled]="busy()" (click)="approve(prompt, choice)">
                {{ choice }}
              </button>
            }
          </div>
          @if (errorMessage()) {
            <p class="prompt-error" role="alert">{{ errorMessage() }}</p>
          }
          <button type="button" class="hh-button hh-button--danger prompt-deny" [disabled]="busy()" (click)="deny(prompt)">
            {{ "account.signInPrompt.deny" | hhTranslate: "No, it's not me" }}
          </button>
        </section>
      } @else if (loading() && !loaded()) {
        <hh-state
          kind="loading"
          [message]="'account.signInPrompt.loading' | hhTranslate: 'Checking for sign-in requests...'"
        />
      } @else if (loadError()) {
        <hh-state kind="error" [message]="loadError()"
          ><button type="button" class="hh-button hh-button--secondary" (click)="refresh()">
            <hh-mobile-icon name="refresh" />{{ "common.retry" | hhTranslate: "Retry" }}
          </button></hh-state
        >
      } @else {
        <hh-state
          kind="empty"
          [message]="'account.signInPrompt.none' | hhTranslate: 'No sign-in is waiting for your approval.'"
        />
      }
    </section>
  `,
  styles: [
    `
      :host {
        display: block;
      }
      .mobile-page {
        display: grid;
        gap: var(--space-md);
      }
      .prompt-card {
        display: grid;
        gap: var(--space-sm);
        justify-items: center;
        padding: var(--space-lg);
        border: 1px solid var(--border-default);
        border-radius: var(--radius-card);
        background: var(--surface-white);
        text-align: center;
      }
      .prompt-card__icon,
      .prompt-outcome__icon {
        display: grid;
        place-items: center;
        width: 56px; /* token-lint-ignore: status icon badge, no matching size token */
        height: 56px; /* token-lint-ignore: status icon badge, no matching size token */
        border-radius: 50%;
        background: var(--color-primary-soft);
        color: var(--color-primary);
      }
      .prompt-outcome__icon {
        background: color-mix(in srgb, var(--color-danger, #b3261e) 12%, var(--surface-white));
        color: var(--color-danger, #b3261e);
      }
      .prompt-outcome--success .prompt-outcome__icon {
        background: color-mix(in srgb, var(--color-success, #1b7f3b) 12%, var(--surface-white));
        color: var(--color-success, #1b7f3b);
      }
      h1 {
        margin: 0;
        font-size: var(--font-size-section);
      }
      p {
        margin: 0;
        color: var(--text-secondary);
        line-height: 1.4;
      }
      .prompt-details {
        display: grid;
        gap: var(--space-xs);
        width: 100%;
        margin: var(--space-xs) 0;
        text-align: left;
      }
      .prompt-details div {
        display: flex;
        justify-content: space-between;
        gap: var(--space-md);
      }
      .prompt-details dt {
        color: var(--text-secondary);
      }
      .prompt-details dd {
        margin: 0;
        font-weight: 600;
        text-align: right;
        overflow-wrap: anywhere;
      }
      .prompt-countdown strong {
        color: var(--text-primary);
        font-variant-numeric: tabular-nums;
      }
      .prompt-instruction {
        margin-top: var(--space-sm);
        color: var(--text-primary);
        font-weight: 600;
      }
      .prompt-choices {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: var(--space-md);
        width: 100%;
      }
      .prompt-choice {
        min-height: 88px; /* token-lint-ignore: large number buttons for touch, no matching size token */
        border: var(--space-hairline) solid var(--color-primary);
        border-radius: var(--radius-card);
        background: var(--surface-white);
        color: var(--color-primary);
        font: inherit;
        font-size: 2.25rem;
        font-weight: 700;
        font-variant-numeric: tabular-nums;
      }
      .prompt-choice:active:not([disabled]) {
        background: var(--color-primary-soft);
      }
      .prompt-choice:focus-visible {
        outline: var(--focus-ring-width-strong, 3px) solid color-mix(in srgb, var(--color-primary) 35%, transparent);
        outline-offset: var(--focus-ring-width, 2px);
      }
      .prompt-choice[disabled] {
        opacity: 0.6;
      }
      .prompt-error {
        color: var(--color-danger, #b3261e);
      }
      .prompt-deny {
        width: 100%;
        min-height: var(--touch-target);
        margin-top: var(--space-sm);
      }
    `,
  ],
})
export class MobileSignInPromptComponent implements OnInit {
  private readonly api = inject(MobileSignInPromptsApiService);
  readonly i18n = inject(HisHopeI18nService);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);

  readonly prompts = signal<MobileSignInPrompt[]>([]);
  readonly now = signal(Date.now());
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly loadError = signal("");
  readonly busy = signal(false);
  readonly errorMessage = signal("");
  readonly outcome = signal<SignInPromptOutcome | null>(null);
  /** The oldest open prompt is answered first. */
  readonly active = computed(() => this.prompts()[0] ?? null);
  readonly countdown = computed(() => {
    const prompt = this.active();
    return prompt ? formatSignInPromptCountdown(prompt.expiresAt, this.now()) : "";
  });

  private pollTimer: ReturnType<typeof setTimeout> | null = null;
  private tickTimer: ReturnType<typeof setInterval> | null = null;
  private pollSubscription: Subscription | null = null;
  /** Answered here; ignored if a poll still returns them. */
  private readonly answered = new Set<string>();
  private stopped = false;
  private readonly onVisibilityChange = () => this.handleVisibilityChange();

  ngOnInit(): void {
    this.document.addEventListener("visibilitychange", this.onVisibilityChange);
    this.destroyRef.onDestroy(() => this.stop());
    this.poll();
  }

  /** Stops polling and timers (screen left). */
  stop(): void {
    this.stopped = true;
    this.document.removeEventListener("visibilitychange", this.onVisibilityChange);
    this.clearPollTimer();
    this.pollSubscription?.unsubscribe();
    this.pollSubscription = null;
    this.stopTicker();
  }

  refresh(): void {
    this.poll();
  }

  poll(): void {
    this.clearPollTimer();
    if (this.stopped || this.isHidden() || (this.pollSubscription && !this.pollSubscription.closed)) return;
    this.loading.set(true);
    this.pollSubscription = this.api.getPrompts().subscribe({
      next: (prompts) => {
        this.loading.set(false);
        this.loaded.set(true);
        this.loadError.set("");
        this.setPrompts(prompts ?? []);
        this.schedule();
      },
      error: (error: HttpErrorResponse) => {
        this.loading.set(false);
        if (!this.loaded()) {
          this.loadError.set(
            this.i18n.t("account.signInPrompt.loadFailed", "Unable to check for sign-in requests (HTTP {{status}}).", {
              status: error?.status || "network",
            }),
          );
        }
        this.schedule();
      },
    });
  }

  approve(prompt: MobileSignInPrompt, choice: number): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.errorMessage.set("");
    this.api.approve(prompt.id, choice).subscribe({
      next: () => this.finish(prompt.id, "approved"),
      error: (error: unknown) => this.fail(prompt.id, classifySignInPromptError(error, "approve"), error),
    });
  }

  deny(prompt: MobileSignInPrompt): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.errorMessage.set("");
    this.api.deny(prompt.id).subscribe({
      next: () => this.finish(prompt.id, "denied"),
      error: (error: unknown) => this.fail(prompt.id, classifySignInPromptError(error, "deny"), error),
    });
  }

  closeOutcome(): void {
    this.outcome.set(null);
  }

  deviceText(prompt: MobileSignInPrompt): string {
    const browserOs = [prompt.browser, prompt.os].filter((part) => !!part).join(" · ");
    const parts = [prompt.deviceName, browserOs].filter((part) => !!part);
    return parts.join(" — ") || this.i18n.t("account.devices.unknown", "Unknown");
  }

  outcomeTitle(outcome: SignInPromptOutcome): string {
    switch (outcome) {
      case "approved":
        return this.i18n.t("account.signInPrompt.approved", "Sign-in approved.");
      case "mismatch":
        return this.i18n.t("account.signInPrompt.mismatchTitle", "The number did not match");
      case "denied":
        return this.i18n.t("account.signInPrompt.deniedTitle", "Sign-in blocked");
      case "expired":
        return this.i18n.t("account.signInPrompt.expiredTitle", "Request expired");
      case "untrusted":
        return this.i18n.t("account.devices.notTrusted", "Not trusted");
    }
  }

  outcomeMessage(outcome: SignInPromptOutcome): string {
    switch (outcome) {
      case "approved":
        return this.i18n.t("account.signInPrompt.approvedMessage", "Go back to the other device to finish signing in.");
      case "mismatch":
        return this.i18n.t(
          "account.signInPrompt.mismatchMessage",
          "The number you picked is not the one shown on the sign-in screen, so that sign-in was blocked. If it was you, start the sign-in again.",
        );
      case "denied":
        return this.i18n.t(
          "account.signInPrompt.deniedMessage",
          "That sign-in was blocked. If you did not try to sign in, change your password and review your devices.",
        );
      case "expired":
        return this.i18n.t("account.signInPrompt.gone", "That sign-in request has expired or was already answered.");
      case "untrusted":
        return this.i18n.t(
          "account.signInPrompt.trustedDeviceRequired",
          "Only a trusted device can approve sign-ins, and this device is not trusted yet.",
        );
    }
  }

  private finish(id: string, outcome: SignInPromptOutcome): void {
    this.busy.set(false);
    this.resolve(id);
    this.outcome.set(outcome);
  }

  private fail(id: string, failure: ReturnType<typeof classifySignInPromptError>, error: unknown): void {
    if (failure !== "failed") {
      this.finish(id, failure);
      return;
    }
    this.busy.set(false);
    const status = error instanceof HttpErrorResponse ? error.status : 0;
    this.errorMessage.set(
      this.i18n.t("account.signInPrompt.failed", "Your answer could not be sent (HTTP {{status}}). Try again.", {
        status: status || "network",
      }),
    );
  }

  private setPrompts(prompts: MobileSignInPrompt[]): void {
    const now = Date.now();
    this.now.set(now);
    const previous = this.active()?.id ?? null;
    const pending = pendingSignInPrompts(prompts, now, this.answered);
    this.prompts.set(pending);
    if (previous && previous !== this.active()?.id) this.errorMessage.set("");
    this.syncTicker();
  }

  private resolve(id: string): void {
    this.answered.add(id);
    this.prompts.set(this.prompts().filter((prompt) => prompt.id !== id));
    this.errorMessage.set("");
    this.syncTicker();
  }

  /** Every second while a prompt is shown: countdown, and expiry of the shown prompt. */
  private tick(): void {
    const now = Date.now();
    this.now.set(now);
    const shown = this.active();
    const live = pendingSignInPrompts(this.prompts(), now, this.answered);
    if (live.length === this.prompts().length) return;
    this.prompts.set(live);
    if (shown && !live.some((prompt) => prompt.id === shown.id) && !this.busy() && !this.outcome()) {
      this.errorMessage.set("");
      this.outcome.set("expired");
    }
    this.syncTicker();
  }

  private syncTicker(): void {
    if (this.active() && !this.stopped && !this.isHidden()) {
      this.tickTimer ??= setInterval(() => this.tick(), 1000);
    } else {
      this.stopTicker();
    }
  }

  private stopTicker(): void {
    if (this.tickTimer) clearInterval(this.tickTimer);
    this.tickTimer = null;
  }

  private handleVisibilityChange(): void {
    if (this.stopped) return;
    if (this.isHidden()) {
      this.clearPollTimer();
      this.stopTicker();
      return;
    }
    this.tick();
    this.syncTicker();
    this.poll();
  }

  private schedule(): void {
    this.clearPollTimer();
    if (this.stopped || this.isHidden()) return;
    this.pollTimer = setTimeout(() => this.poll(), SIGN_IN_PROMPT_POLL_MS);
  }

  private clearPollTimer(): void {
    if (this.pollTimer) clearTimeout(this.pollTimer);
    this.pollTimer = null;
  }

  private isHidden(): boolean {
    return this.document.visibilityState === "hidden";
  }
}
