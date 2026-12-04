import { ChangeDetectionStrategy, Component, input } from "@angular/core";
import { RouterLink } from "@angular/router";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { LEGAL_TERMS_VERSION, legalPagePath } from "../legal/merchant";

interface AgreementLink {
  path: string;
  labelKey: string;
}

/**
 * "By placing an order, you agree to the Terms, Returns, Shipping, Payment and Privacy" with a
 * link to each page. Place it next to the order button; record LEGAL_TERMS_VERSION (also exposed
 * as `version`) with the order.
 *
 * Inputs:
 * - `prefixKey`: translation key of the sentence start (default "buyer.legal.links.prefix").
 * - `newTab`: open the policies in a new tab so the checkout form keeps its state (default true).
 */
@Component({
  selector: "app-legal-links",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, HisHopeTranslatePipe],
  template: `
    <p class="legal-links" data-testid="legal-links">
      {{ prefixKey() | hhTranslate }}
      @for (link of links; track link.path; let last = $last; let index = $index) {
        @if (last) {
          {{ "buyer.legal.links.and" | hhTranslate }}
        }
        <a
          [routerLink]="link.path"
          [target]="newTab() ? '_blank' : undefined"
          [attr.rel]="newTab() ? 'noopener' : null"
          >{{ link.labelKey | hhTranslate }}</a
        >{{ last ? "." : index < links.length - 2 ? "," : "" }}
      }
    </p>
  `,
  styles: [
    `
      .legal-links { margin: 0; font-size: var(--font-size-caption); line-height: 1.55; color: var(--text-secondary); }
      .legal-links a { color: var(--color-primary); text-decoration: underline; text-underline-offset: 2px; }
    `,
  ],
})
export class LegalLinksComponent {
  readonly prefixKey = input("buyer.legal.links.prefix");
  readonly newTab = input(true);

  /** The terms version these links point to; checkout stores it with the order. */
  readonly version = LEGAL_TERMS_VERSION;

  readonly links: readonly AgreementLink[] = [
    { path: legalPagePath("terms"), labelKey: "buyer.legal.links.terms" },
    { path: legalPagePath("returns"), labelKey: "buyer.legal.links.returns" },
    { path: legalPagePath("shipping"), labelKey: "buyer.legal.links.shipping" },
    { path: legalPagePath("payment"), labelKey: "buyer.legal.links.payment" },
    { path: legalPagePath("privacy"), labelKey: "buyer.legal.links.privacy" },
  ];
}
