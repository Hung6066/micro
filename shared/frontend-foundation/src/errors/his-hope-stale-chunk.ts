/**
 * After a deploy, a tab opened on the previous build still references lazy chunks
 * (chunk-XXXX.js) that the new build no longer has. Loading one fails with
 * "Failed to fetch dynamically imported module" (Chromium), "Importing a module script failed"
 * (Safari) or "error loading dynamically imported module" (Firefox). The fix is to load the new
 * index.html: reload the page once.
 */
const STALE_CHUNK_PATTERN =
  /Failed to fetch dynamically imported module|Importing a module script failed|error loading dynamically imported module|Failed to load module script|ChunkLoadError|Loading chunk [\w-]+ failed/i;

/** sessionStorage key holding the time of the last automatic reload. */
export const HIS_HOPE_STALE_CHUNK_RELOAD_KEY = "hh-stale-chunk-reload-at";

/** A second failure within this window means the reload did not help: stop reloading. */
const RELOAD_GUARD_MS = 60_000;

/** True when the error (or a wrapped rejection/cause) is a failed lazy-chunk import. */
export function isHisHopeStaleChunkError(error: unknown, depth = 0): boolean {
  if (error == null || depth > 3) return false;
  if (typeof error === "string") return STALE_CHUNK_PATTERN.test(error);
  if (typeof error !== "object") return false;
  const candidate = error as { name?: unknown; message?: unknown; rejection?: unknown; cause?: unknown };
  if (candidate.name === "ChunkLoadError") return true;
  if (typeof candidate.message === "string" && STALE_CHUNK_PATTERN.test(candidate.message)) return true;
  // Zone wraps unhandled promise rejections; ES2022 errors may carry a cause.
  return isHisHopeStaleChunkError(candidate.rejection, depth + 1) || isHisHopeStaleChunkError(candidate.cause, depth + 1);
}

/**
 * Reloads the page once for a stale-chunk error. Returns true when a reload was started, false
 * when the error is something else or the page was already reloaded for this within the guard
 * window (then the caller reports the error as usual instead of looping).
 */
export function reloadOnceForStaleChunk(
  error: unknown,
  win: Pick<Window, "location" | "sessionStorage"> | undefined = typeof window === "undefined" ? undefined : window,
  now: number = Date.now(),
): boolean {
  if (!win || !isHisHopeStaleChunkError(error)) return false;
  try {
    const last = Number(win.sessionStorage.getItem(HIS_HOPE_STALE_CHUNK_RELOAD_KEY) ?? 0);
    if (Number.isFinite(last) && now - last < RELOAD_GUARD_MS) return false;
    win.sessionStorage.setItem(HIS_HOPE_STALE_CHUNK_RELOAD_KEY, String(now));
  } catch {
    // Storage blocked: without a guard a reload could loop, so let the caller report instead.
    return false;
  }
  win.location.reload();
  return true;
}
