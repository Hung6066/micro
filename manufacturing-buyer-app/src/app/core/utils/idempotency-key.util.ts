/**
 * A fresh key for one mutating request (checkout, RFQ). Keep it while retrying that request,
 * make a new one once it succeeds: the API derives the resource id from it, so a retry after
 * a lost response returns the first result instead of creating a duplicate.
 */
export function newIdempotencyKey(): string {
  if (typeof crypto !== "undefined" && typeof crypto.randomUUID === "function") {
    return crypto.randomUUID();
  }
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}
