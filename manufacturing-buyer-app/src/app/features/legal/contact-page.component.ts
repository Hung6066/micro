import { ChangeDetectionStrategy, Component, OnInit, inject } from "@angular/core";
import { Title } from "@angular/platform-browser";
import { RouterLink } from "@angular/router";
import { MatIconModule } from "@angular/material/icon";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { MerchantInfoComponent } from "../../core/components/merchant-info.component";
import { LEGAL_PAGES, MERCHANT, telHref } from "../../core/legal/merchant";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, MatIconModule, HisHopeTranslatePipe, MerchantInfoComponent],
  template: `
    <section class="page-shell page-shell--narrow" data-testid="legal-contact">
      <div class="fx-container">
        <header class="page-head">
          <div>
            <p class="page-head__eyebrow">{{ "buyer.legal.contact.eyebrow" | hhTranslate }}</p>
            <h1>{{ "buyer.legal.contact.title" | hhTranslate }}</h1>
            <p>{{ "buyer.legal.contact.subtitle" | hhTranslate }}</p>
          </div>
        </header>

        <div class="legal-card fx-card">
          <h2>{{ "buyer.legal.contact.channels" | hhTranslate }}</h2>
          <div class="contact-actions">
            <a class="fx-btn-primary" [href]="hotlineHref"><mat-icon aria-hidden="true">call</mat-icon>{{ "buyer.legal.contact.call" | hhTranslate }}: {{ merchant.hotline }}</a>
            <a class="fx-btn-outline" [href]="'mailto:' + merchant.email"><mat-icon aria-hidden="true">mail</mat-icon>{{ "buyer.legal.contact.write" | hhTranslate }}: {{ merchant.email }}</a>
          </div>
          <p class="legal-hint">
            <a routerLink="/rfq">{{ "buyer.legal.contact.wholesale" | hhTranslate }}</a>
          </p>
        </div>

        <div class="legal-card fx-card">
          <h2>{{ "buyer.legal.footer.company" | hhTranslate }}</h2>
          <app-merchant-info layout="page" />
        </div>

        <nav class="legal-related" [attr.aria-label]="'buyer.legal.footer.policies' | hhTranslate">
          <h2>{{ "buyer.legal.footer.policies" | hhTranslate }}</h2>
          <ul>
            @for (page of pages; track page.id) {
              <li><a [routerLink]="page.path">{{ page.labelKey | hhTranslate }}</a></li>
            }
          </ul>
        </nav>
      </div>
    </section>
  `,
  styleUrls: ["./legal-page.scss"],
  styles: [
    `
      .contact-actions a { display: inline-flex; align-items: center; gap: 0.4rem; text-decoration: none; }
      .contact-actions mat-icon { font-size: 18px; width: 18px; height: 18px; }
    `,
  ],
})
export class ContactPageComponent implements OnInit {
  private readonly title = inject(Title);
  private readonly i18n = inject(HisHopeI18nService);

  readonly merchant = MERCHANT;
  readonly hotlineHref = telHref(MERCHANT.hotline);
  readonly pages = LEGAL_PAGES;

  ngOnInit(): void {
    this.title.setTitle(`${this.i18n.t("buyer.legal.contact.title")} | Nacoms`);
  }
}
