import { ChangeDetectionStrategy, Component, input } from "@angular/core";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { MERCHANT, formatLegalDate, telHref } from "../legal/merchant";

/**
 * Merchant identity required on a notified e-commerce website: legal name, head office,
 * enterprise/tax code with its date, contact and the complaints contact. Values come from
 * MERCHANT; unknown values (empty strings) are not rendered.
 */
@Component({
  selector: "app-merchant-info",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <address class="merchant" [class.merchant--page]="layout() === 'page'" data-testid="merchant-info">
      <p class="merchant__name" data-testid="merchant-legal-name">{{ merchant.legalName }}</p>
      @if (layout() === "page") {
        <p>
          <span class="merchant__label">{{ "buyer.legal.merchant.internationalName" | hhTranslate }}:</span>
          {{ merchant.internationalName }} ({{ merchant.shortName }})
        </p>
      }
      <p>
        <span class="merchant__label">{{ "buyer.legal.merchant.address" | hhTranslate }}:</span>
        {{ merchant.address }}
      </p>
      <p data-testid="merchant-enterprise-code">
        <span class="merchant__label">{{ "buyer.legal.merchant.enterpriseCode" | hhTranslate }}:</span>
        {{ merchant.enterpriseCode }},
        {{ "buyer.legal.merchant.registeredOn" | hhTranslate: "buyer.legal.merchant.registeredOn" : { date: registeredOn } }}
        @if (merchant.registrationIssuer) {
          <span data-testid="merchant-issuer">
            — {{ "buyer.legal.merchant.issuer" | hhTranslate }}: {{ merchant.registrationIssuer }}
          </span>
        }
      </p>
      @if (layout() === "page") {
        <p>
          <span class="merchant__label">{{ "buyer.legal.merchant.representative" | hhTranslate }}:</span>
          {{ merchant.legalRepresentative }}
        </p>
        <p>
          <span class="merchant__label">{{ "buyer.legal.merchant.sector" | hhTranslate }}:</span>
          {{ "buyer.legal.merchant.sectorValue" | hhTranslate }}
        </p>
      }
      <p>
        <span class="merchant__label">{{ "buyer.legal.merchant.hotline" | hhTranslate }}:</span>
        <a [href]="hotlineHref">{{ merchant.hotline }}</a>
        ·
        <span class="merchant__label">{{ "buyer.legal.merchant.email" | hhTranslate }}:</span>
        <a [href]="'mailto:' + merchant.email">{{ merchant.email }}</a>
      </p>
      <p data-testid="merchant-complaints">
        <span class="merchant__label">{{ "buyer.legal.merchant.complaints" | hhTranslate }}:</span>
        {{ merchant.complaints.departmentKey | hhTranslate }} —
        <a [href]="'mailto:' + merchant.complaints.email">{{ merchant.complaints.email }}</a>,
        <a [href]="complaintsHotlineHref">{{ merchant.complaints.hotline }}</a>
      </p>
    </address>
  `,
  styles: [
    `
      :host { display: block; }
      .merchant { font-style: normal; display: grid; gap: 0.3rem; font-size: var(--font-size-caption); line-height: 1.55; }
      .merchant p { margin: 0; }
      .merchant__name { font-weight: var(--font-weight-bold); color: inherit; }
      .merchant__label { font-weight: var(--font-weight-semibold); }
      .merchant a { color: inherit; text-decoration: underline; text-underline-offset: 2px; }
      .merchant--page { gap: 0.55rem; font-size: var(--font-size-body); }
      .merchant--page .merchant__name { font-size: var(--font-size-input, 1.1rem); }
    `,
  ],
})
export class MerchantInfoComponent {
  /** "footer": compact block for the dark site footer; "page": full block for the contact page. */
  readonly layout = input<"footer" | "page">("footer");

  readonly merchant = MERCHANT;
  readonly registeredOn = formatLegalDate(MERCHANT.registeredOn);
  readonly hotlineHref = telHref(MERCHANT.hotline);
  readonly complaintsHotlineHref = telHref(MERCHANT.complaints.hotline);
}
