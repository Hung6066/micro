import { HttpInterceptorFn } from "@angular/common/http";
import { IF_MATCH_ROW_VERSION, ifMatchHeaderValue } from "../http/row-version";

const READ_METHODS = new Set(["GET", "HEAD", "OPTIONS"]);

/**
 * Plan 2.6: adds `If-Match: "<rowVersion>"` to a write that carries the record's version in
 * `IF_MATCH_ROW_VERSION` (see `ifMatch()`). Reads never get it, and a header set explicitly by the
 * caller wins. A 409 `concurrency_conflict` is passed through untouched: the page shows it and
 * offers a reload, nothing is retried or overwritten here.
 */
export const rowVersionInterceptor: HttpInterceptorFn = (req, next) => {
  const version = req.context.get(IF_MATCH_ROW_VERSION);
  if (!version || READ_METHODS.has(req.method.toUpperCase()) || req.headers.has("If-Match")) return next(req);
  return next(req.clone({ setHeaders: { "If-Match": ifMatchHeaderValue(version) } }));
};
