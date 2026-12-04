import { DestroyRef, Injectable, InjectionToken, inject } from "@angular/core";
import {
  HisHopeErrorEvent,
  HisHopeErrorReportingService,
  HisHopePerformanceMetric,
  HisHopePerformanceTelemetryService,
} from "@his-hope/frontend-foundation";

/** IdentityService ingestion endpoint, reached through the app's own /api proxy. */
export const CLIENT_TELEMETRY_ENDPOINT = "/api/v1/errors/client-telemetry";

export interface ClientTelemetryOptions {
  /** Off in local development: nothing is sent. */
  enabled: boolean;
  /** Application name the backend accepts (^[a-z0-9][a-z0-9-]{0,63}$). */
  app: string;
  /** Share of page loads whose web vitals are sent (0..1). */
  vitalsSampleRate: number;
  /** Share of warnings (4xx responses) sent; fatal errors and errors are always sent. */
  warningSampleRate: number;
  /** Queue flush interval. */
  flushIntervalMs: number;
}

export const CLIENT_TELEMETRY_OPTIONS = new InjectionToken<Partial<ClientTelemetryOptions>>("CLIENT_TELEMETRY_OPTIONS");

const DEFAULT_OPTIONS: ClientTelemetryOptions = {
  enabled: true,
  app: "internal-operator-app",
  vitalsSampleRate: 0.25,
  warningSampleRate: 0.25,
  flushIntervalMs: 10_000,
};

/** Backend caps per request; extra entries wait for the next batch. */
const MAX_ERRORS_PER_BATCH = 20;
const MAX_QUEUED_ERRORS = 50;
const DUPLICATE_WINDOW_MS = 60_000;
const WEB_VITALS = new Set(["LCP", "INP", "CLS", "FCP", "TTFB"]);
/** Expected flows, not faults: session expiry, signature prompts, edit conflicts. */
const IGNORED_STATUS = new Set([401, 409, 428]);

export interface ClientTelemetryError {
  severity: "fatal" | "error" | "warning";
  message: string;
  route: string;
  statusCode?: number;
  errorCode?: string;
  correlationId?: string;
}

export interface ClientTelemetryVital {
  name: string;
  value: number;
  route: string;
}

/**
 * Removes what must not leave the browser: query strings and fragments, e-mail addresses,
 * bearer/JWT tokens and long opaque values. Record ids in paths become ":id".
 */
export function scrubText(value: string, maxLength = 500): string {
  return value
    .replace(/\b(https?:\/\/[^\s?#"']+)[?#][^\s"']*/gi, "$1")
    .replace(/(\/[^\s?#"']*)\?[^\s"']*/g, "$1")
    .replace(/[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/gi, "[email]")
    .replace(/\bBearer\s+[A-Za-z0-9._~+/=-]+/gi, "Bearer [token]")
    .replace(/\beyJ[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*/g, "[token]")
    .replace(/[A-Za-z0-9+/_-]{32,}={0,2}/g, "[redacted]")
    .slice(0, maxLength);
}

/** Path only, ids collapsed, so a route never carries a query string or a record identifier. */
export function scrubRoute(path: string): string {
  const pathOnly = path.split(/[?#]/)[0] || "/";
  return pathOnly
    .replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, ":id")
    .replace(/\/\d{3,}(?=\/|$)/g, "/:id")
    .slice(0, 200);
}

/**
 * Sends errors and web vitals from HisHopeErrorReportingService and HisHopePerformanceTelemetryService
 * to the backend in small batches. Best effort: sampling, a bounded queue, no personal data, and any
 * failure is swallowed (never reported again, so a broken endpoint cannot loop).
 */
@Injectable({ providedIn: "root" })
export class ClientTelemetryService {
  private readonly errorReporting = inject(HisHopeErrorReportingService);
  private readonly performanceTelemetry = inject(HisHopePerformanceTelemetryService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly options: ClientTelemetryOptions = { ...DEFAULT_OPTIONS, ...inject(CLIENT_TELEMETRY_OPTIONS, { optional: true }) };

  private errors: ClientTelemetryError[] = [];
  private readonly vitals = new Map<string, ClientTelemetryVital>();
  private readonly recent = new Map<string, number>();
  private sampleVitals = false;
  private started = false;
  private timer?: ReturnType<typeof setInterval>;

  start(): void {
    if (this.started || !this.options.enabled || typeof window === "undefined" || typeof fetch !== "function") return;
    this.started = true;
    this.sampleVitals = Math.random() < this.options.vitalsSampleRate;
    this.errorReporting.configure((event) => this.recordError(event));
    this.performanceTelemetry.configure((metric) => this.recordMetric(metric));

    this.timer = setInterval(() => this.flush(false), this.options.flushIntervalMs);
    const onHidden = () => {
      if (document.visibilityState === "hidden") this.flush(true);
    };
    const onPageHide = () => this.flush(true);
    document.addEventListener("visibilitychange", onHidden);
    window.addEventListener("pagehide", onPageHide);
    this.destroyRef.onDestroy(() => {
      clearInterval(this.timer);
      document.removeEventListener("visibilitychange", onHidden);
      window.removeEventListener("pagehide", onPageHide);
    });
  }

  recordError(event: HisHopeErrorEvent): void {
    try {
      if (event.statusCode !== undefined && IGNORED_STATUS.has(event.statusCode)) return;
      if (event.url?.includes(CLIENT_TELEMETRY_ENDPOINT)) return;
      if (event.severity === "warning" && Math.random() >= this.options.warningSampleRate) return;

      const entry: ClientTelemetryError = {
        severity: event.severity,
        message: scrubText(event.message || event.title || "Unknown error"),
        route: scrubRoute(window.location.pathname),
        statusCode: event.statusCode,
        errorCode: event.errorCode ? scrubText(event.errorCode, 64) : undefined,
        correlationId: event.correlationId && /^[A-Za-z0-9-]{1,64}$/.test(event.correlationId) ? event.correlationId : undefined,
      };
      const signature = `${entry.severity}|${entry.statusCode ?? ""}|${entry.message}|${entry.route}`;
      const now = Date.now();
      const seen = this.recent.get(signature);
      if (seen !== undefined && now - seen < DUPLICATE_WINDOW_MS) return;
      this.recent.set(signature, now);
      if (this.recent.size > 200) this.recent.clear();

      if (this.errors.length >= MAX_QUEUED_ERRORS) return;
      this.errors.push(entry);
      if (entry.severity === "fatal" || this.errors.length >= MAX_ERRORS_PER_BATCH) this.flush(false);
    } catch {
      // Telemetry must never break the app.
    }
  }

  recordMetric(metric: HisHopePerformanceMetric): void {
    if (!this.sampleVitals || !WEB_VITALS.has(metric.name) || !Number.isFinite(metric.duration)) return;
    // Keep the latest value per vital (CLS accumulates): it is sent when the page is hidden.
    this.vitals.set(metric.name, {
      name: metric.name,
      value: Math.max(0, Math.min(600_000, metric.name === "CLS" ? Number(metric.duration.toFixed(4)) : Math.round(metric.duration))),
      route: scrubRoute(window.location.pathname),
    });
  }

  /** Sends queued errors; web vitals only on page hide (their values are final then). */
  flush(pageHidden: boolean): void {
    const errors = this.errors.splice(0, MAX_ERRORS_PER_BATCH);
    const vitals = pageHidden ? [...this.vitals.values()] : [];
    if (pageHidden) this.vitals.clear();
    if (errors.length === 0 && vitals.length === 0) return;
    this.send({ app: this.options.app, errors, vitals });
  }

  protected send(body: { app: string; errors: ClientTelemetryError[]; vitals: ClientTelemetryVital[] }): void {
    try {
      const headers: Record<string, string> = { "Content-Type": "application/json" };
      // The gateway requires the CSRF token on cookie-authenticated POSTs.
      const csrf = readCookie("hishop_csrf");
      if (csrf) headers["X-CSRF-Token"] = csrf;
      void fetch(CLIENT_TELEMETRY_ENDPOINT, {
        method: "POST",
        credentials: "same-origin",
        keepalive: true,
        headers,
        body: JSON.stringify(body),
      }).catch(() => undefined);
    } catch {
      // Best effort only.
    }
  }
}

function readCookie(name: string): string | null {
  if (typeof document === "undefined") return null;
  const match = document.cookie.match(new RegExp(`(?:^|; )${name}=([^;]*)`));
  if (!match) return null;
  try {
    return decodeURIComponent(match[1]);
  } catch {
    return null;
  }
}
