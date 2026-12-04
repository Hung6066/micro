import { ChangeDetectionStrategy, Component, computed, effect, inject } from "@angular/core";
import { toSignal } from "@angular/core/rxjs-interop";
import { Title } from "@angular/platform-browser";
import { ActivatedRoute, RouterLink } from "@angular/router";
import { map } from "rxjs";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { legalDocument, legalLocale } from "../../core/legal/legal-content";
import {
  CONTACT_PAGE_PATH,
  LEGAL_EFFECTIVE_DATE,
  LEGAL_PAGES,
  LEGAL_TERMS_VERSION,
  LegalPageId,
  formatLegalDate,
} from "../../core/legal/merchant";

/** One policy page; the route's `data.policy` names which (see LEGAL_PAGES). */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, HisHopeTranslatePipe],
  template: `
    <article class="page-shell page-shell--narrow" [attr.data-testid]="'legal-' + policyId()">
      <div class="fx-container">
        <header class="page-head">
          <div>
            <p class="page-head__eyebrow">{{ "buyer.legal.policy.eyebrow" | hhTranslate }}</p>
            <h1>{{ doc().title }}</h1>
            <p>{{ doc().summary }}</p>
            <p class="legal-meta">
              <span>{{ "buyer.legal.policy.effective" | hhTranslate: "buyer.legal.policy.effective" : { date: effectiveDate } }}</span>
              <span>{{ "buyer.legal.policy.version" | hhTranslate: "buyer.legal.policy.version" : { version: version } }}</span>
            </p>
          </div>
        </header>

        <div class="legal-body fx-card">
          @for (section of doc().sections; track section.heading) {
            <section>
              <h2>{{ section.heading }}</h2>
              @for (paragraph of section.paragraphs ?? []; track $index) {
                <p>{{ paragraph }}</p>
              }
              @if (section.steps?.length) {
                <ol>
                  @for (step of section.steps; track $index) {
                    <li>{{ step }}</li>
                  }
                </ol>
              }
              @if (section.bullets?.length) {
                <ul>
                  @for (bullet of section.bullets; track $index) {
                    <li>{{ bullet }}</li>
                  }
                </ul>
              }
            </section>
          }
        </div>

        <nav class="legal-related" [attr.aria-label]="'buyer.legal.policy.related' | hhTranslate">
          <h2>{{ "buyer.legal.policy.related" | hhTranslate }}</h2>
          <ul>
            @for (page of otherPages(); track page.id) {
              <li><a [routerLink]="page.path">{{ page.labelKey | hhTranslate }}</a></li>
            }
            <li><a [routerLink]="contactPath">{{ "buyer.legal.page.contact" | hhTranslate }}</a></li>
          </ul>
        </nav>
      </div>
    </article>
  `,
  styleUrls: ["./legal-page.scss"],
})
export class PolicyPageComponent {
  private readonly i18n = inject(HisHopeI18nService);
  private readonly title = inject(Title);

  readonly policyId = toSignal(
    inject(ActivatedRoute).data.pipe(map((data) => data["policy"] as LegalPageId)),
    { requireSync: true },
  );
  readonly doc = computed(() => legalDocument(this.policyId(), legalLocale(this.i18n.locale())));
  readonly otherPages = computed(() => LEGAL_PAGES.filter((page) => page.id !== this.policyId()));

  readonly effectiveDate = formatLegalDate(LEGAL_EFFECTIVE_DATE);
  readonly version = LEGAL_TERMS_VERSION;
  readonly contactPath = CONTACT_PAGE_PATH;

  constructor() {
    effect(() => this.title.setTitle(`${this.doc().title} | Nacoms`));
  }
}
