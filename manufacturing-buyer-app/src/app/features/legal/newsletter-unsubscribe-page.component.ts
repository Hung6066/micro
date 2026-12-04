import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from "@angular/core";
import { FormsModule } from "@angular/forms";
import { Title } from "@angular/platform-browser";
import { RouterLink } from "@angular/router";
import { MatButtonModule } from "@angular/material/button";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { ContentApiService } from "../../core/services/content-api.service";
import { legalPagePath } from "../../core/legal/merchant";

/**
 * Newsletter unsubscribe by e-mail. The API answers the same whether or not the e-mail was
 * subscribed, so the page always shows the same neutral confirmation.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, MatButtonModule, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow" data-testid="newsletter-unsubscribe">
      <div class="fx-container">
        <header class="page-head">
          <div>
            <p class="page-head__eyebrow">{{ "buyer.legal.unsubscribe.eyebrow" | hhTranslate }}</p>
            <h1>{{ "buyer.legal.unsubscribe.title" | hhTranslate }}</h1>
            <p>{{ "buyer.legal.unsubscribe.subtitle" | hhTranslate }}</p>
          </div>
        </header>

        <form class="legal-card fx-card form-grid" (ngSubmit)="submit()">
          <label>
            {{ "buyer.legal.unsubscribe.email" | hhTranslate }}
            <input [(ngModel)]="email" name="unsubscribeEmail" type="email" required autocomplete="email" maxlength="320" />
          </label>
          @if (statusKey()) {
            <p class="form-status" [class.form-status--success]="done()" role="status">{{ statusKey() | hhTranslate }}</p>
          }
          <div>
            <button mat-flat-button color="primary" type="submit" [disabled]="submitting()">
              {{ (submitting() ? "buyer.processing" : "buyer.legal.unsubscribe.submit") | hhTranslate }}
            </button>
          </div>
        </form>

        <p class="legal-hint">
          <a [routerLink]="privacyPath">{{ "buyer.legal.privacyLink" | hhTranslate }}</a>
        </p>
      </div>
    </section>
  `,
  styleUrls: ["./legal-page.scss"],
})
export class NewsletterUnsubscribePageComponent implements OnInit {
  private readonly api = inject(ContentApiService);
  private readonly title = inject(Title);
  private readonly i18n = inject(HisHopeI18nService);

  email = "";
  readonly submitting = signal(false);
  readonly done = signal(false);
  readonly statusKey = signal("");
  readonly privacyPath = legalPagePath("privacy");

  ngOnInit(): void {
    this.title.setTitle(`${this.i18n.t("buyer.legal.unsubscribe.title")} | Nacoms`);
  }

  submit(): void {
    const email = this.email.trim();
    this.done.set(false);
    if (!/^[^\s@]+@[^\s@]+$/.test(email)) {
      this.statusKey.set("buyer.legal.unsubscribe.invalid");
      return;
    }
    this.submitting.set(true);
    this.statusKey.set("");
    this.api.unsubscribeNewsletter(email).subscribe({
      next: () => {
        this.statusKey.set("buyer.legal.unsubscribe.done");
        this.done.set(true);
        this.email = "";
        this.submitting.set(false);
      },
      error: () => {
        this.statusKey.set("buyer.legal.unsubscribe.error");
        this.submitting.set(false);
      },
    });
  }
}
