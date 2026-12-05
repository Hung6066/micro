/**
 * Client-side checks mirroring the Manufacturing API (Gs1Identifiers / TradeCodes): GS1 mod-10 check
 * digits for GTIN-8/12/13/14 and GLN-13, and the Vietnam 8-digit HS code. The API validates again on save.
 */

/** Drops the spaces and hyphens people type to group digits. */
export function normalizeGs1(value: string | null | undefined): string {
  return (value ?? "").trim().replace(/[\s-]/g, "");
}

/** The GS1 mod-10 check digit of a digit string (weights 3,1,3,… from the right). */
export function gs1CheckDigit(digits: string): number {
  let sum = 0;
  for (let i = 0; i < digits.length; i++) {
    const digit = digits.charCodeAt(digits.length - 1 - i) - 48;
    sum += i % 2 === 0 ? digit * 3 : digit;
  }
  return (10 - (sum % 10)) % 10;
}

function hasValidCheckDigit(value: string): boolean {
  return /^\d{2,}$/.test(value) && gs1CheckDigit(value.slice(0, -1)) === Number(value[value.length - 1]);
}

/** GTIN-8, GTIN-12, GTIN-13 or GTIN-14 with a correct check digit. */
export function isValidGtin(value: string | null | undefined): boolean {
  const gtin = normalizeGs1(value);
  return [8, 12, 13, 14].includes(gtin.length) && hasValidCheckDigit(gtin);
}

/** 13-digit GLN with a correct check digit. */
export function isValidGln(value: string | null | undefined): boolean {
  const gln = normalizeGs1(value);
  return gln.length === 13 && hasValidCheckDigit(gln);
}

/** A GS1 company prefix: 6 to 12 digits. */
export function isValidCompanyPrefix(value: string | null | undefined): boolean {
  return /^\d{6,12}$/.test(normalizeGs1(value));
}

/** An 8-digit HS code as NNNN.NN.NN or 8 digits; null when the format is wrong. */
export function normalizeHsCode(value: string | null | undefined): string | null {
  const compact = (value ?? "").trim().replace(/\s/g, "");
  const digits = /^\d{4}\.\d{2}\.\d{2}$/.test(compact) ? compact.replace(/\./g, "") : compact;
  return /^\d{8}$/.test(digits) ? `${digits.slice(0, 4)}.${digits.slice(4, 6)}.${digits.slice(6)}` : null;
}

/**
 * Value for an update request: an empty field clears the stored code (""), a typed one is sent as typed.
 * (The API keeps the stored code when the field is left out entirely.)
 */
export function codeForUpdate(value: string | null | undefined): string {
  return normalizeGs1(value) ? (value ?? "").trim() : "";
}

/** Value for a create request: undefined when empty, so the field is left out. */
export function codeForCreate(value: string | null | undefined): string | undefined {
  return normalizeGs1(value) ? (value ?? "").trim() : undefined;
}
