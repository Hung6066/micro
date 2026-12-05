import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  HostListener,
  OnInit,
  computed,
  inject,
  signal,
  viewChild,
} from "@angular/core";
import { DOCUMENT } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Subscription } from "rxjs";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import {
  AccountDevicesApiService,
  SIGN_IN_PROMPT_CLOSED,
  SIGN_IN_PROMPT_MISMATCH,
  SignInPrompt,
} from "../services/account-devices-api.service";
import { formatCountdown } from "../utils/relative-time.util";

/** Poll interval while the tab is visible. */
export const SIGN_IN_PROMPT_POLL_MS = 5_000;
/** Upper bound of the error back-off. */
export const SIGN_IN_PROMPT_MAX_BACKOFF_MS = 60_000;

/** Delay before the next poll after `consecutiveErrors` failures in a row (5 s, 10 s, 20 s, ... 60 s). */
export function signInPromptPollDelay(consecutiveErrors: number): number {
  if (consecutiveErrors <= 0) return SIGN_IN_PROMPT_POLL_MS;
  return Math.min(SIGN_IN_PROMPT_POLL_MS * 2 ** consecutiveErrors, SIGN_IN_PROMPT_MAX_BACKOFF_MS);
}

type PromptOutcome = "mismatch" | "denied";

const FOCUSABLE = 'button:not([disabled]), [href], input, select, textarea, [tabindex]:not([tabindex="-1"])';

/**
 * "Is this you?" sign-in approval. Mounted once in the shell while signed in (destroying it stops
 * polling): polls `GET sign-in-prompts` every 5 s while the tab is visible, backs off on errors, and
 * shows the oldest pending prompt as a modal with the three numbers to pick from.
 */
@Component({
  selector: "app-sign-in-prompt",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    @if (outcome(); as result) {
      <div class="hh-dialog-backdrop" role="presentation">
        <section
          #dialog
          class="hh-dialog sign-in-prompt"
          role="alertdialog"
          aria-modal="true"
          [attr.aria-labelledby]="titleId"
          [attr.aria-describedby]="messageId"
        >
          <div class="hh-dialog__icon material-icons sign-in-prompt__icon--danger" aria-hidden="true">gpp_bad</div>
          @if (result === "mismatch") {
            <h2 [id]="titleId">{{ "account.signInPrompt.mismatchTitle" | hhTranslate: "The number did not match" }}</h2>
            <p [id]="messageId">
              {{
                "account.signInPrompt.mismatchMessage"
                  | hhTranslate
                    : "The number you picked is not the one shown on the sign-in screen, so that sign-in was blocked. If it was you, start the sign-in again."
              }}
            </p>
          } @else {
            <h2 [id]="titleId">{{ "account.signInPrompt.deniedTitle" | hhTranslate: "Sign-in blocked" }}</h2>
            <p [id]="messageId">
              {{
                "account.signInPrompt.deniedMessage"
                  | hhTranslate
                    : "That sign-in was blocked. If you did not try to sign in, change your password and review your devices."
              }}
            </p>
          }
          <div class="hh-dialog__actions">
            <button type="button" class="hh-button hh-button--primary" (click)="closeOutcome()">
              {{ "common.close" | hhTranslate: "Close" }}
            </button>
          </div>
        </section>
      </div>
    } @else if (active(); as prompt) {
      <div class="hh-dialog-backdrop" role="presentation">
        <section
          #dialog
          class="hh-dialog sign-in-prompt"
          role="alertdialog"
          aria-modal="true"
          [attr.aria-labelledby]="titleId"
          [attr.aria-describedby]="messageId"
          [attr.aria-busy]="busy()"
        >
          <div class="hh-dialog__icon material-icons" aria-hidden="true">phonelink_lock</div>
          <h2 [id]="titleId">{{ "account.signInPrompt.title" | hhTranslate: "Is this you signing in?" }}</h2>
          <p [id]="messageId">
            {{
              "account.signInPrompt.message"
                | hhTranslate: "Someone is signing in to your account. Approve only if it is you."
            }}
          </p>
          <dl class="sign-in-prompt__details">
            <dt>{{ "account.signInPrompt.device" | hhTranslate: "Device" }}</dt>
            <dd>{{ deviceText(prompt) }}</dd>
            <dt>{{ "account.signInPrompt.location" | hhTranslate: "Approximate location" }}</dt>
            <dd>{{ prompt.approximateLocation || ("account.devices.unknown" | hhTranslate: "Unknown") }}</dd>
            <dt>{{ "account.signInPrompt.ip" | hhTranslate: "IP address" }}</dt>
            <dd>{{ prompt.lastIpMasked || "-" }}</dd>
            <dt>{{ "account.signInPrompt.time" | hhTranslate: "Time" }}</dt>
            <dd>{{ timeText(prompt) }}</dd>
          </dl>
          <p class="sign-in-prompt__countdown" aria-live="off">
            {{ "account.signInPrompt.expiresIn" | hhTranslate: "Expires in" }}
            <strong>{{ countdown() }}</strong>
          </p>
          <p class="sign-in-prompt__instruction" [id]="choicesLabelId">
            {{ "account.signInPrompt.pickNumber" | hhTranslate: "Pick the number shown on the sign-in screen" }}
          </p>
          <div class="sign-in-prompt__choices" role="group" [attr.aria-labelledby]="choicesLabelId">
            @for (choice of prompt.choices; track $index) {
              <button
                type="button"
                class="sign-in-prompt__choice"
                [disabled]="busy()"
                (click)="approve(prompt, choice)"
              >
                {{ choice }}
              </button>
            }
          </div>
          @if (errorMessage()) {
            <p class="sign-in-prompt__error" role="alert">{{ errorMessage() }}</p>
          }
          <div class="hh-dialog__actions">
            <button type="button" class="hh-button hh-button--danger" [disabled]="busy()" (click)="deny(prompt)">
              {{ "account.signInPrompt.deny" | hhTranslate: "No, it's not me" }}
            </button>
          </div>
        </section>
      </div>
    }
  `,
  styles: [
    `
      .sign-in-prompt { max-width: 440px; }
      .sign-in-prompt__icon--danger { color: var(--color-danger); }
      .sign-in-prompt__details {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--space-2xs) var(--space-md);
        margin: var(--space-sm) 0;
        text-align: left;
      }
      .sign-in-prompt__details dt { color: var(--text-secondary); }
      .sign-in-prompt__details dd { margin: 0; font-weight: var(--font-weight-semibold); overflow-wrap: anywhere; }
      .sign-in-prompt__countdown { color: var(--text-secondary); }
      .sign-in-prompt__instruction { margin-top: var(--space-md); font-weight: var(--font-weight-semibold); }
      .sign-in-prompt__choices { display: flex; justify-content: center; gap: var(--space-md); margin: var(--space-sm) 0; }
      .sign-in-prompt__choice {
        min-width: 4.5rem;
        min-height: 4.5rem;
        border: var(--space-hairline) solid var(--color-primary);
        border-radius: var(--radius-card);
        background: var(--surface-white);
        color: var(--color-primary);
        font: inherit;
        font-size: var(--font-size-display-md, 2rem);
        font-weight: var(--font-weight-bold);
        cursor: pointer;
      }
      .sign-in-prompt__choice:hover:not([disabled]) { background: color-mix(in srgb, var(--color-primary) 10%, var(--surface-white)); }
      .sign-in-prompt__choice:focus-visible { outline: var(--focus-ring-width, 2px) solid var(--color-primary); outline-offset: var(--focus-ring-offset, 2px); }
      .sign-in-prompt__choice[disabled] { opacity: 0.6; cursor: progress; }
      .sign-in-prompt__error { color: var(--color-danger); }
    `,
  ],
})
export class SignInPromptComponent implements OnInit {
  private readonly api = inject(AccountDevicesApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dialog = viewChild<ElementRef<HTMLElement>>("dialog");

  readonly titleId = `sign-in-prompt-title-${Math.random().toString(36).slice(2)}`;
  readonly messageId = `sign-in-prompt-message-${Math.random().toString(36).slice(2)}`;
  readonly choicesLabelId = `sign-in-prompt-choices-${Math.random().toString(36).slice(2)}`;

  readonly prompts = signal<SignInPrompt[]>([]);
  readonly now = signal(Date.now());
  readonly busy = signal(false);
  readonly errorMessage = signal("");
  readonly outcome = signal<PromptOutcome | null>(null);
  /** The oldest unexpired prompt is shown first. */
  readonly active = computed(() => this.prompts()[0] ?? null);
  readonly countdown = computed(() => {
    const prompt = this.active();
    return prompt ? formatCountdown(prompt.expiresAt, new Date(this.now())) : "";
  });

  /** Consecutive poll failures, drives the back-off. */
  consecutiveErrors = 0;
  private pollTimer: ReturnType<typeof setTimeout> | null = null;
  private tickTimer: ReturnType<typeof setInterval> | null = null;
  private pollSubscription: Subscription | null = null;
  /** Prompts answered here; ignored if a poll still returns them. */
  private readonly answered = new Set<string>();
  private shownId: string | null = null;
  private previouslyFocused: HTMLElement | null = null;
  private stopped = false;
  private readonly onVisibilityChange = () => this.handleVisibilityChange();

  ngOnInit(): void {
    this.document.addEventListener("visibilitychange", this.onVisibilityChange);
    this.destroyRef.onDestroy(() => this.stop());
    if (!this.isHidden()) this.poll();
  }

  /** Stops polling and timers for good (component destroyed = signed out). */
  stop(): void {
    this.stopped = true;
    this.document.removeEventListener("visibilitychange", this.onVisibilityChange);
    this.clearPollTimer();
    this.pollSubscription?.unsubscribe();
    this.pollSubscription = null;
    this.stopTicker();
  }

  poll(): void {
    this.clearPollTimer();
    if (this.stopped || this.isHidden() || (this.pollSubscription && !this.pollSubscription.closed)) return;
    this.pollSubscription = this.api.getSignInPrompts().subscribe({
      next: (prompts) => {
        this.consecutiveErrors = 0;
        this.setPrompts(prompts ?? []);
        this.schedule(SIGN_IN_PROMPT_POLL_MS);
      },
      error: () => {
        this.consecutiveErrors += 1;
        this.schedule(signInPromptPollDelay(this.consecutiveErrors));
      },
    });
  }

  approve(prompt: SignInPrompt, choice: number): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.errorMessage.set("");
    this.api.approveSignInPrompt(prompt.id, choice).subscribe({
      next: () => {
        this.busy.set(false);
        this.resolve(prompt.id);
        this.toast.success(this.i18n.t("account.signInPrompt.approved", "Sign-in approved."), { duration: 3000 });
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(false);
        const code = (error?.error as { errorCode?: string } | null)?.errorCode;
        if (error.status === 409 && (!code || code === SIGN_IN_PROMPT_MISMATCH)) {
          this.resolve(prompt.id);
          this.outcome.set("mismatch");
          this.focusDialogSoon();
          return;
        }
        if (error.status === 404 || error.status === 410 || (error.status === 409 && code === SIGN_IN_PROMPT_CLOSED)) {
          this.resolve(prompt.id);
          this.toast.info(
            this.i18n.t("account.signInPrompt.gone", "That sign-in request has expired or was already answered."),
            { duration: 4000 },
          );
          return;
        }
        this.errorMessage.set(this.actionFailed(error));
      },
    });
  }

  deny(prompt: SignInPrompt): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.errorMessage.set("");
    this.api.denySignInPrompt(prompt.id).subscribe({
      next: () => {
        this.busy.set(false);
        this.resolve(prompt.id);
        this.outcome.set("denied");
        this.focusDialogSoon();
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(false);
        const code = (error?.error as { errorCode?: string } | null)?.errorCode;
        if (error.status === 404 || error.status === 410 || (error.status === 409 && code === SIGN_IN_PROMPT_CLOSED)) {
          this.resolve(prompt.id);
          return;
        }
        this.errorMessage.set(this.actionFailed(error));
      },
    });
  }

  closeOutcome(): void {
    this.outcome.set(null);
    if (this.active()) this.focusDialogSoon();
    else this.restoreFocus();
  }

  deviceText(prompt: SignInPrompt): string {
    const browserOs = [prompt.browser, prompt.os].filter((part) => !!part).join(" · ");
    const parts = [prompt.deviceName, browserOs].filter((part) => !!part);
    return parts.join(" — ") || this.i18n.t("account.devices.unknown", "Unknown");
  }

  timeText(prompt: SignInPrompt): string {
    return prompt.createdAt
      ? this.i18n.formatDate(prompt.createdAt, { dateStyle: "medium", timeStyle: "medium" })
      : "-";
  }

  /** Keeps Tab inside the open dialog. */
  @HostListener("document:keydown", ["$event"])
  onKeydown(event: KeyboardEvent): void {
    if (event.key !== "Tab") return;
    const dialog = this.dialog()?.nativeElement;
    if (!dialog) return;
    const focusable = Array.from(dialog.querySelectorAll<HTMLElement>(FOCUSABLE));
    if (!focusable.length) {
      event.preventDefault();
      return;
    }
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    const current = this.document.activeElement;
    if (!dialog.contains(current)) {
      event.preventDefault();
      first.focus();
    } else if (event.shiftKey && current === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && current === last) {
      event.preventDefault();
      first.focus();
    }
  }

  private handleVisibilityChange(): void {
    if (this.stopped) return;
    if (this.isHidden()) {
      this.clearPollTimer();
      return;
    }
    this.tick();
    this.poll();
  }

  private setPrompts(prompts: SignInPrompt[]): void {
    const now = Date.now();
    this.now.set(now);
    const pending = prompts
      .filter((prompt) => !this.answered.has(prompt.id) && new Date(prompt.expiresAt).getTime() > now)
      .sort((a, b) => new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime());
    this.prompts.set(pending);
    this.onPromptsChanged();
  }

  private resolve(id: string): void {
    this.answered.add(id);
    this.prompts.set(this.prompts().filter((prompt) => prompt.id !== id));
    this.errorMessage.set("");
    this.onPromptsChanged();
  }

  private tick(): void {
    const now = Date.now();
    this.now.set(now);
    const current = this.prompts();
    const live = current.filter((prompt) => new Date(prompt.expiresAt).getTime() > now);
    if (live.length !== current.length) {
      this.prompts.set(live);
      this.errorMessage.set("");
      this.onPromptsChanged();
    }
  }

  private onPromptsChanged(): void {
    const active = this.active();
    if (active) this.startTicker();
    else this.stopTicker();
    const id = active?.id ?? null;
    if (id === this.shownId) return;
    if (!this.shownId && id) this.previouslyFocused = this.document.activeElement as HTMLElement | null;
    this.shownId = id;
    if (id) this.focusDialogSoon();
    else if (!this.outcome()) this.restoreFocus();
  }

  private startTicker(): void {
    if (this.tickTimer || this.stopped) return;
    this.tickTimer = setInterval(() => this.tick(), 1000);
  }

  private stopTicker(): void {
    if (this.tickTimer) clearInterval(this.tickTimer);
    this.tickTimer = null;
  }

  private schedule(delay: number): void {
    this.clearPollTimer();
    if (this.stopped || this.isHidden()) return;
    this.pollTimer = setTimeout(() => this.poll(), delay);
  }

  private clearPollTimer(): void {
    if (this.pollTimer) clearTimeout(this.pollTimer);
    this.pollTimer = null;
  }

  private isHidden(): boolean {
    return this.document.visibilityState === "hidden";
  }

  private focusDialogSoon(): void {
    setTimeout(() => this.dialog()?.nativeElement.querySelector<HTMLElement>(FOCUSABLE)?.focus());
  }

  private restoreFocus(): void {
    const target = this.previouslyFocused;
    this.previouslyFocused = null;
    if (target && this.document.contains(target)) setTimeout(() => target.focus());
  }

  private actionFailed(error: HttpErrorResponse): string {
    return this.i18n.t("account.signInPrompt.failed", "Your answer could not be sent (HTTP {{status}}). Try again.", {
      status: error.status || "network",
    });
  }
}
