import { HttpContext, HttpContextToken, HttpErrorResponse } from "@angular/common/http";

/**
 * Optimistic concurrency with ManufacturingService (plan 2.6).
 *
 * Records people edit (lots, production orders and batches, deviations, CAPA, purchase orders,
 * recipes, product specifications, suppliers, quality samples, maintenance work orders) come back
 * with `rowVersion`. A write about one of them sends that version as `If-Match: "<rowVersion>"`;
 * when someone else changed the record in between, the API answers 409 problem+json with
 * `errorCode: "concurrency_conflict"` and nothing is written. A request without `If-Match` keeps
 * the old last-writer-wins behaviour, so a record without a known version is simply sent without it.
 *
 * A service method attaches the version with `{ context: ifMatch(record) }`; `rowVersionInterceptor`
 * turns it into the header. The version is always the one the user was looking at: never refreshed
 * behind their back and never taken from a 409, so a conflict can't be overwritten silently.
 */
export const IF_MATCH_ROW_VERSION = new HttpContextToken<string | null>(() => null);

/** Any DTO the API versions; `rowVersion` is absent on responses from an older ManufacturingService. */
export interface RowVersioned {
  rowVersion?: string | number | null;
}

export const CONCURRENCY_CONFLICT_CODE = "concurrency_conflict";

/**
 * A record whose version is sent, or the version itself. Typed loosely on purpose: the shared
 * contract DTOs don't declare `rowVersion` yet, but the API sends it on the ones it versions.
 */
export type RowVersionSource = RowVersioned | object | string | null | undefined;

/** The version of a record (or a version string), trimmed; null when unknown. */
export function rowVersionOf(record: RowVersionSource): string | null {
  const value = typeof record === "string" ? record : (record as RowVersioned | null | undefined)?.rowVersion;
  const trimmed = typeof value === "string" ? value.trim() : typeof value === "number" && Number.isFinite(value) ? String(value) : "";
  return trimmed ? trimmed : null;
}

/** HttpContext carrying the record's version for `If-Match`; an empty context when the version is unknown. */
export function ifMatch(record: RowVersionSource, context = new HttpContext()): HttpContext {
  const version = rowVersionOf(record);
  return version ? context.set(IF_MATCH_ROW_VERSION, version) : context;
}

/** `If-Match` value of a version: a strong entity tag, i.e. the version in double quotes. */
export function ifMatchHeaderValue(version: string): string {
  const bare = version.trim().replace(/^W\//, "").replace(/^"(.*)"$/, "$1");
  return `"${bare}"`;
}

/** True for the API's 409 `concurrency_conflict` (someone else changed the record first). */
export function isConcurrencyConflict(error: unknown): boolean {
  if (!(error instanceof HttpErrorResponse) || error.status !== 409) return false;
  const body = error.error as { errorCode?: unknown; code?: unknown } | null;
  return !!body && typeof body === "object" && (body.errorCode === CONCURRENCY_CONFLICT_CODE || body.code === CONCURRENCY_CONFLICT_CODE);
}
