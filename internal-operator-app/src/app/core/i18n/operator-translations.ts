import { operatorCommerceTranslations } from "./operator-commerce-translations";
import { operatorCommonTranslations } from "./operator-common-translations";
import { operatorContentTranslations } from "./operator-content-translations";
import { operatorGovernanceTranslations } from "./operator-governance-translations";
import { operatorPrintTranslations } from "./operator-print-translations";
import { operatorCodesTranslations } from "./operator-codes-translations";

/**
 * Every operator-owned translation bundle. app.config.ts imports this module
 * lazily (one chunk, off the initial bundle); later bundles override earlier
 * ones for the same key.
 */
export const operatorTranslations = [
  operatorContentTranslations,
  operatorCommerceTranslations,
  operatorGovernanceTranslations,
  operatorCommonTranslations,
  operatorPrintTranslations,
  operatorCodesTranslations,
];
