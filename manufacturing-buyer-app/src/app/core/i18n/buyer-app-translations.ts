import { buyerLegalTranslations } from "./buyer-legal-translations";
import { buyerTranslations } from "./buyer-translations";

/** Every buyer-owned translation bundle; app.config.ts imports this module lazily (one chunk, off the initial bundle). */
export const buyerAppTranslations = [buyerTranslations, buyerLegalTranslations];
