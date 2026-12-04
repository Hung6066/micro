import { ChangeDetectionStrategy, Component, inject, signal } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { MatButtonModule } from "@angular/material/button";
import { RouterLink } from "@angular/router";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ContentApiService } from "../services/content-api.service";
import { NEWSLETTER_UNSUBSCRIBE_PATH, legalPagePath } from "../legal/merchant";

@Component({
  selector: "app-newsletter-signup",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, MatButtonModule, HisHopeTranslatePipe],
  template: `
    <form class="newsletter" data-testid="buyer-newsletter" (ngSubmit)="submit()">
      <h4>{{ "buyer.newsletter.title" | hhTranslate }}</h4>
      <p>{{ "buyer.newsletter.subtitle" | hhTranslate }}</p>
      <div class="newsletter__row">
        <input
          [(ngModel)]="email"
          name="newsletterEmail"
          type="email"
          required
          [placeholder]="'buyer.newsletter.placeholder' | hhTranslate"
        />
        <button mat-flat-button color="primary" type="submit" [disabled]="submitting()">
          {{ (submitting() ? "buyer.processing" : "buyer.newsletter.submit") | hhTranslate }}
        </button>
      </div>
      <!-- Consent for marketing e-mail must be explicit: the box is never pre-ticked. -->
      <label class="newsletter__consent">
        <input
          type="checkbox"
          name="newsletterConsent"
          data-testid="newsletter-consent"
          [ngModel]="consent()"
          (ngModelChange)="consent.set($event)"
        />
        <span>{{ "buyer.legal.newsletter.consent" | hhTranslate }}</span>
      </label>
      <p class="newsletter__notice">
        {{ "buyer.legal.newsletter.notice" | hhTranslate }}
        <a [routerLink]="unsubscribePath">{{ "buyer.legal.newsletter.unsubscribe" | hhTranslate }}</a>
        ·
        <a [routerLink]="privacyPath">{{ "buyer.legal.privacyLink" | hhTranslate }}</a>
      </p>
      @if (statusKey()) {
        <p class="newsletter__status" [class.newsletter__status--success]="submitted()">
          {{ statusKey() | hhTranslate }}
        </p>
      }
    </form>
  `,
  styles: [
    `
      .newsletter h4 {
        margin: 0 0 var(--space-2xs);
        font-size: var(--font-size-body);
        font-weight: var(--font-weight-bold);
      }
      .newsletter p {
        margin: 0 0 var(--space-sm);
        color: var(--text-secondary);
        font-size: var(--font-size-caption);
        line-height: var(--leading-body);
      }
      .newsletter__row {
        display: flex;
        gap: var(--space-sm);
        flex-wrap: wrap;
      }
      .newsletter__row input {
        flex: 1 1 12rem;
        min-width: 0;
        padding: 0.65rem 0.85rem;
        border: 1px solid var(--border-default);
        border-radius: var(--radius-input, var(--radius-button));
        background: var(--surface-white);
        color: var(--text-primary);
        font: inherit;
      }
      .newsletter__status {
        margin: var(--space-sm) 0 0;
        font-size: var(--font-size-caption);
        color: var(--color-primary-deep);
      }
      .newsletter__status--success {
        color: var(--color-success, var(--color-primary-deep));
      }
      .newsletter__consent {
        display: flex;
        gap: var(--space-xs, 0.5rem);
        align-items: flex-start;
        margin-top: var(--space-sm);
        font-size: var(--font-size-caption);
        line-height: var(--leading-body);
        cursor: pointer;
      }
      .newsletter__consent input {
        flex: none;
        margin-top: 0.2rem;
      }
      .newsletter .newsletter__notice {
        margin: var(--space-2xs, 0.35rem) 0 0;
      }
      .newsletter__notice a {
        color: inherit;
        text-decoration: underline;
        text-underline-offset: 2px;
      }
      /* In the dark footer: the footer's inverse text colours, readable like the rest of the footer. */
      :host-context(footer) .newsletter h4,
      :host-context(footer) .newsletter__consent {
        color: var(--buyer-on-inverse);
      }
      :host-context(footer) .newsletter p {
        color: var(--buyer-on-inverse-muted);
      }
    `,
  ],
})
export class NewsletterSignupComponent {
  private readonly api = inject(ContentApiService);

  email = "";
  /** Explicit, unticked-by-default consent; nothing is sent without it. */
  readonly consent = signal(false);
  readonly submitting = signal(false);
  readonly submitted = signal(false);
  readonly statusKey = signal("");
  readonly privacyPath = legalPagePath("privacy");
  readonly unsubscribePath = NEWSLETTER_UNSUBSCRIBE_PATH;

  submit(): void {
    this.submitted.set(false);
    if (!this.consent()) {
      this.statusKey.set("buyer.legal.newsletter.consentRequired");
      return;
    }
    this.submitting.set(true);
    this.statusKey.set("");
    this.api.subscribeNewsletter(this.email.trim()).subscribe({
      next: () => {
        this.statusKey.set("buyer.newsletter.success");
        this.submitted.set(true);
        this.email = "";
        this.consent.set(false);
        this.submitting.set(false);
      },
      error: () => {
        this.statusKey.set("buyer.newsletter.error");
        this.submitting.set(false);
      },
    });
  }
}
