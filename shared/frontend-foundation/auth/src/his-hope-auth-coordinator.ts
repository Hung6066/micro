import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { BehaviorSubject, EMPTY, Observable, ReplaySubject, Subscription, of, throwError, timer } from 'rxjs';
import { catchError, exhaustMap, finalize, map, shareReplay, switchMap, take, tap } from 'rxjs/operators';
import { OidcSecurityService } from 'angular-auth-oidc-client';

export interface HisHopeAuthOptions {
  defaultReturnUrl: string;
  loginRoute?: string;
  sessionStatusUrl?: string;
  mfaStatusUrl?: string;
  sessionExchangeUrl?: string;
  /** OIDC client identifier used to resolve the BFF portal/tenant claims. */
  bffClientId?: string;
  logoutUrl?: string;
  /** Use the server-side HttpOnly session contract instead of browser OIDC tokens. */
  bffOnly?: boolean;
  /** How long a session-status answer is reused by guards (default 30 s). */
  sessionStatusTtlMs?: number;
  /** Interval of the revocation check run by the leader tab (default 10 s). */
  sessionMonitorIntervalMs?: number;
  /** Delay before the first revocation check (default 5 s). */
  sessionMonitorInitialDelayMs?: number;
  /**
   * BroadcastChannel name shared by the tabs of one origin; the leader lock
   * name derives from it. Only specs override it (default `hishop_auth`).
   */
  authChannelName?: string;
}

export interface IdentitySessionStatus {
  authenticated: boolean;
  userName?: string;
  /** ADR 017 portal class carried by the Identity cookie, when present. */
  portalClass?: string;
}

export interface SessionStatusRequestOptions {
  /** Bypass the cache (but still join a request already in flight). */
  forceRefresh?: boolean;
}

export interface IdentityMfaStatus {
  enabled: boolean;
  requiresMfa: boolean;
}

const AUTH_CHANNEL = 'hishop_auth';
const DEFAULT_SESSION_STATUS_TTL_MS = 30_000;
const DEFAULT_SESSION_MONITOR_INTERVAL_MS = 10_000;
const DEFAULT_SESSION_MONITOR_INITIAL_DELAY_MS = 5_000;
/** A re-check on focus/online is skipped when a check finished this recently. */
const SESSION_RECHECK_MIN_AGE_MS = 2_000;
const RETURN_URL_KEY = 'auth_return_url';
const SSO_LOGIN_IN_PROGRESS_KEY = 'hishop_sso_login_in_progress_until';
const SSO_SUPPRESSED_UNTIL_KEY = 'hishop_sso_suppressed_until';

export class HisHopeAuthCoordinator {
  private readonly authenticatedSubject = new ReplaySubject<boolean>(1);
  private readonly checkAuthInit$ = new ReplaySubject<void>(1);
  private readonly sessionStatusUrl: string;
  private readonly sessionExchangeUrl: string;
  private readonly mfaStatusUrl: string;
  private readonly logoutUrl: string;
  private readonly loginRequestsUrl: string;
  private readonly defaultReturnUrl: string;
  private readonly loginRoute: string;
  private readonly bffOnly: boolean;
  private readonly bffClientId?: string;
  private lastAuthenticated = false;
  private ssoLoginInProgress = false;
  private refreshAccessTokenInFlight$?: Observable<boolean>;
  private exchangeBffSessionInFlight$?: Observable<void>;

  private readonly sessionStatusTtlMs: number;
  private readonly sessionMonitorIntervalMs: number;
  private readonly sessionMonitorInitialDelayMs: number;
  private readonly authChannelName: string;
  private readonly leaderLockName: string;
  private readonly sessionStatusSubject = new BehaviorSubject<IdentitySessionStatus | null>(null);
  /** When the cached status was answered by the server (ms since epoch); 0 = none. */
  private sessionStatusCheckedAt = 0;
  /**
   * Bumped by every invalidation. A request started before a sign-out must
   * not write its (now stale) answer back into the cache.
   */
  private sessionStatusGeneration = 0;
  private sessionStatusInFlight$?: Observable<IdentitySessionStatus>;
  private authChannel?: BroadcastChannel;
  private monitorSubscription?: Subscription;
  private readonly removeListeners: Array<() => void> = [];
  private leader = false;
  private leadershipRequest?: AbortController;
  private releaseLeadership?: () => void;
  private disposed = false;

  readonly isAuthenticated$: Observable<boolean> = this.authenticatedSubject.asObservable();

  /**
   * Latest Identity session status known to this tab (its own requests or the
   * leader tab's checks), or null after login/logout/sign-in-required.
   */
  readonly sessionStatus$: Observable<IdentitySessionStatus | null> = this.sessionStatusSubject.asObservable();

  /**
   * True after the BFF session exchange answered 403: the signed-in Identity
   * account may not use this portal (e.g. not a member of its tenant). The app
   * stays signed out locally and stops retrying, but keeps the shared Identity
   * session so other portals in the same browser are not signed out.
   */
  private readonly portalAccessDeniedSubject = new BehaviorSubject<boolean>(false);
  readonly portalAccessDenied$: Observable<boolean> = this.portalAccessDeniedSubject.asObservable();

  constructor(
    private readonly oidcSecurityService: OidcSecurityService,
    private readonly http: HttpClient,
    private readonly router: Router,
    options: HisHopeAuthOptions,
  ) {
    this.defaultReturnUrl = options.defaultReturnUrl;
    this.loginRoute = options.loginRoute ?? '/auth/login';
    this.bffOnly = options.bffOnly ?? false;
    this.bffClientId = options.bffClientId;
    this.sessionStatusTtlMs = options.sessionStatusTtlMs ?? DEFAULT_SESSION_STATUS_TTL_MS;
    this.sessionMonitorIntervalMs = options.sessionMonitorIntervalMs ?? DEFAULT_SESSION_MONITOR_INTERVAL_MS;
    this.sessionMonitorInitialDelayMs = options.sessionMonitorInitialDelayMs ?? DEFAULT_SESSION_MONITOR_INITIAL_DELAY_MS;
    this.authChannelName = options.authChannelName ?? AUTH_CHANNEL;
    this.leaderLockName = `${this.authChannelName}_session_monitor`;
    const origin = typeof window !== 'undefined' ? window.location.origin : '';
    this.sessionStatusUrl =
      options.sessionStatusUrl ??
      (origin ? `${origin}/api/v1/auth/session-status` : '/api/v1/auth/session-status');
    this.sessionExchangeUrl = options.sessionExchangeUrl ?? this.sessionStatusUrl.replace(/\/session-status$/, '/session/exchange');
    this.mfaStatusUrl = options.mfaStatusUrl ?? this.sessionStatusUrl.replace(/\/session-status$/, '/mfa/status');
    this.logoutUrl = options.logoutUrl ?? this.sessionStatusUrl.replace(/\/session-status$/, '/logout');
    this.loginRequestsUrl = this.sessionStatusUrl.replace(/\/session-status$/, '/login-requests');

    if (!this.bffOnly) {
      this.oidcSecurityService.isAuthenticated$.subscribe((result) => {
        this.lastAuthenticated = result.isAuthenticated;
        this.authenticatedSubject.next(result.isAuthenticated);
      });
    }

    if (this.bffOnly) {
      // The exchange is kept on every load: session-status only reports the
      // Identity cookie, not hishop_sid, and the exchange is what binds the
      // domain-wide hishop_sid to this portal's client (tenant membership,
      // portal_class). The status answer is cached, so route guards reuse it.
      this.getSessionStatus({ forceRefresh: true }).pipe(
        take(1),
        switchMap((status) => status.authenticated
          ? this.exchangeBffSession().pipe(map(() => true))
          : of(false)),
        catchError(() => of(false)),
        tap((authenticated) => {
          this.lastAuthenticated = authenticated;
          this.authenticatedSubject.next(authenticated);
        }),
        finalize(() => this.completeCheckAuthInit()),
      ).subscribe();
    } else if (!this.isAuthCallbackRoute()) {
      this.oidcSecurityService
        .checkAuth()
        .pipe(
          take(1),
          switchMap((result) => result.isAuthenticated ? this.requireCompletedMfa().pipe(
            switchMap((completed) => completed ? this.exchangeBffSession() : of(void 0)),
          ) : of(void 0)),
          finalize(() => this.completeCheckAuthInit()),
        )
        .subscribe();
    }

    this.initBroadcastChannel();
    this.startSsoSessionMonitor();
  }

  checkAuth(): Observable<void> {
    return this.checkAuthInit$.asObservable();
  }

  /**
   * Identity session status, reused for `sessionStatusTtlMs` (30 s) so route
   * guards do not call session-status on every navigation. Concurrent callers
   * share one request. Errors are never cached: callers must fail closed.
   */
  getSessionStatus(options: SessionStatusRequestOptions = {}): Observable<IdentitySessionStatus> {
    const cached = this.sessionStatusSubject.value;
    if (!options.forceRefresh && cached && Date.now() - this.sessionStatusCheckedAt < this.sessionStatusTtlMs) {
      return of(cached);
    }
    if (!this.sessionStatusInFlight$) {
      const generation = this.sessionStatusGeneration;
      const request$: Observable<IdentitySessionStatus> = this.http
        .get<IdentitySessionStatus>(this.sessionStatusUrl, { withCredentials: true })
        .pipe(
          take(1),
          map((response) => this.normalizeSessionStatus(response)),
          tap((status) => {
            if (generation !== this.sessionStatusGeneration) return;
            const checkedAt = Date.now();
            this.storeSessionStatus(status, checkedAt);
            this.postToTabs({ type: 'SESSION_STATUS', status, checkedAt });
          }),
          finalize(() => {
            if (this.sessionStatusInFlight$ === request$) this.sessionStatusInFlight$ = undefined;
          }),
          shareReplay({ bufferSize: 1, refCount: false }),
        );
      this.sessionStatusInFlight$ = request$;
    }
    return this.sessionStatusInFlight$;
  }

  /** Drops the cached status; the next caller asks the server again. */
  invalidateSessionStatus(): void {
    this.sessionStatusGeneration++;
    this.sessionStatusInFlight$ = undefined;
    this.sessionStatusCheckedAt = 0;
    if (this.sessionStatusSubject.value !== null) this.sessionStatusSubject.next(null);
  }

  /** Stops the monitor, leaves the leader election and closes the channel. */
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    this.monitorSubscription?.unsubscribe();
    for (const remove of this.removeListeners.splice(0)) remove();
    this.leaveLeaderElection();
    this.authChannel?.close();
    this.authChannel = undefined;
  }

  /** True while this tab holds the session-monitor leader lock. */
  get isSessionMonitorLeader(): boolean {
    return this.leader;
  }

  login(returnUrl?: string): void {
    // An explicit sign-in (possibly as another account) clears a prior denial.
    this.portalAccessDeniedSubject.next(false);
    this.invalidateSessionStatus();
    const safeReturnUrl = this.safeReturnUrl(returnUrl);
    if (safeReturnUrl) sessionStorage.setItem(RETURN_URL_KEY, safeReturnUrl);
    else sessionStorage.removeItem(RETURN_URL_KEY);
    if (this.bffOnly) {
      this.markSsoLoginInProgress();
      const authorityOrigin = new URL(this.sessionStatusUrl, window.location.origin).origin;
      const target = safeReturnUrl ?? this.defaultReturnUrl;
      // Return through the SPA origin so Identity redirects back to the Angular app,
      // not to a non-existent /auth/login route on the Identity host.
      const callbackRoute = `${window.location.origin}${this.loginRoute}?returnUrl=${encodeURIComponent(target)}`;
      const legacyLoginUrl = new URL(`${authorityOrigin}/Account/Login`);
      legacyLoginUrl.searchParams.set('returnUrl', callbackRoute);
      legacyLoginUrl.searchParams.set('spaOrigin', window.location.origin);
      // Pushed sign-in request (the BFF counterpart of OAuth PAR): the return URL is stored
      // server-side and bound to this browser, so the login URL carries only an opaque id.
      // Any failure (older IdentityService, network) keeps the plain login URL.
      this.http
        .post<{ loginRequest?: unknown }>(this.loginRequestsUrl, { returnUrl: callbackRoute }, { withCredentials: true })
        .pipe(take(1))
        .subscribe({
          next: (response) => {
            const id = response?.loginRequest;
            if (typeof id !== 'string' || !/^[A-Za-z0-9_-]{16,64}$/.test(id)) {
              this.assignLocation(legacyLoginUrl.toString());
              return;
            }
            const loginUrl = new URL(`${authorityOrigin}/Account/Login`);
            loginUrl.searchParams.set('login_request', id);
            this.assignLocation(loginUrl.toString());
          },
          error: () => this.assignLocation(legacyLoginUrl.toString()),
        });
      return;
    }
    this.oidcLogin();
  }

  /** Full-page navigation; a separate method so specs can observe it. */
  protected assignLocation(url: string): void {
    window.location.assign(url);
  }

  oidcLogin(): void {
    if (this.bffOnly) {
      this.login();
      return;
    }
    this.markSsoLoginInProgress();
    this.oidcSecurityService.authorize();
  }

  logout(): void {
    this.invalidateSessionStatus();
    this.markSsoLogout();
    this.broadcastLogout();
    sessionStorage.removeItem(RETURN_URL_KEY);
    this.http.post(this.logoutUrl, {}, { withCredentials: true }).pipe(
      catchError(() => of(void 0)),
      finalize(() => {
        if (this.bffOnly) {
          this.lastAuthenticated = false;
          this.authenticatedSubject.next(false);
          this.router.navigate([this.loginRoute]);
        } else {
          this.oidcSecurityService.logoff().subscribe();
        }
      }),
    ).subscribe();
  }

  trySsoLogin(returnUrl?: string): Observable<boolean> {
    // In BFF mode the Identity cookie is established by the full-document
    // redirect. The SPA returns to /auth/login while the in-progress marker
    // is still present, so that marker must not suppress the cookie exchange.
    // Token-based OIDC flows retain the suppression guard to avoid loops.
    // BFF login must keep polling after a full-document redirect. A transient
    // local logout marker can be written while the SPA is bootstrapping; if it
    // suppressed BFF polling, an authenticated Identity cookie would never be
    // exchanged into the local hishop session. Suppression remains relevant
    // only to token-based OIDC flows to prevent redirect loops.
    if (!this.bffOnly && (this.isSsoLoginInProgress() || this.isSsoSuppressed())) {
      return of(false);
    }
    // The same account was already refused by this portal: polling would only
    // replay the forbidden exchange.
    if (this.portalAccessDeniedSubject.value) {
      return of(false);
    }

    return this.getSessionStatus({ forceRefresh: true }).pipe(
      take(1),
      switchMap((status) => {
        if (!status.authenticated) return of(false);

        // The browser can arrive at the SPA login route after the Identity
        // provider has already completed passkey/MFA. In BFF mode, reuse that
        // authenticated Identity cookie and establish the local BFF session;
        // restarting /Account/Login here creates a redirect loop.
        if (this.bffOnly) {
          return this.exchangeBffSession().pipe(
            map(() => true),
            tap(() => {
              const target = this.safeReturnUrl(returnUrl)
                ?? this.safeReturnUrl(sessionStorage.getItem(RETURN_URL_KEY))
                ?? this.safeReturnUrl(this.defaultReturnUrl) ?? '/';
              this.lastAuthenticated = true;
              this.authenticatedSubject.next(true);
              this.clearSsoLoginInProgress();
              sessionStorage.removeItem(RETURN_URL_KEY);
              this.router.navigateByUrl(target);
            }),
          );
        }

        this.login(returnUrl);
        return of(true);
      }),
      catchError(() => of(false)),
    );
  }

  getAccessToken(): Observable<string> {
    if (this.bffOnly) return of('');
    return this.oidcSecurityService.getAccessToken();
  }

  /**
   * Refreshes the OIDC access token once for all concurrent 401 responses.
   * The shared interceptor uses this seam so every web app follows the same
   * recovery policy without issuing a refresh storm.
   */
  refreshAccessToken(): Observable<boolean> {
    if (this.bffOnly) {
      return this.exchangeBffSession().pipe(
        map(() => true),
        catchError(() => of(false)),
      );
    }
    if (!this.refreshAccessTokenInFlight$) {
      this.refreshAccessTokenInFlight$ = this.oidcSecurityService.forceRefreshSession().pipe(
        map(({ isAuthenticated }) => isAuthenticated),
        catchError(() => of(false)),
        tap((refreshed) => {
          if (!refreshed) this.forceLocalLogout();
        }),
        finalize(() => {
          this.refreshAccessTokenInFlight$ = undefined;
        }),
        shareReplay({ bufferSize: 1, refCount: false }),
      );
    }

    return this.refreshAccessTokenInFlight$;
  }

  /** Ends the local session when the refresh token/session is no longer valid. */
  handleSessionExpired(): void {
    this.forceLocalLogout();
  }

  handleCallback(): Observable<boolean> {
    if (this.bffOnly) {
      return this.getSessionStatus({ forceRefresh: true }).pipe(
        switchMap((status) => status.authenticated
          ? this.exchangeBffSession().pipe(map(() => true))
          : of(false)),
        tap((authenticated) => {
          this.lastAuthenticated = authenticated;
          this.authenticatedSubject.next(authenticated);
          this.clearSsoLoginInProgress();
          if (authenticated) {
            const returnUrl = this.safeReturnUrl(sessionStorage.getItem(RETURN_URL_KEY))
              ?? this.safeReturnUrl(this.defaultReturnUrl) ?? '/';
            sessionStorage.removeItem(RETURN_URL_KEY);
            this.router.navigateByUrl(returnUrl);
          } else {
            this.router.navigate([this.loginRoute]);
          }
        }),
        catchError(() => of(false)),
      );
    }
    return this.oidcSecurityService.checkAuth().pipe(
      switchMap(({ isAuthenticated }) => isAuthenticated
        ? this.requireCompletedMfa().pipe(
          switchMap((completed) => completed
            ? this.exchangeBffSession().pipe(map(() => true))
            : of(false)),
        )
        : of(false)),
      tap((isAuthenticated) => {
        this.clearSsoLoginInProgress();
        if (isAuthenticated) {
          const returnUrl = this.safeReturnUrl(sessionStorage.getItem(RETURN_URL_KEY)) ?? this.safeReturnUrl(this.defaultReturnUrl) ?? '/';
          sessionStorage.removeItem(RETURN_URL_KEY);
          this.router.navigateByUrl(returnUrl);
        } else {
          this.router.navigate([this.loginRoute]);
        }
      }),
      finalize(() => this.completeCheckAuthInit()),
    );
  }

  private initBroadcastChannel(): void {
    try {
      const channel = new BroadcastChannel(this.authChannelName);
      channel.onmessage = (event: MessageEvent) => this.onTabMessage(event.data);
      this.authChannel = channel;
    } catch {
      /* BroadcastChannel not supported */
    }
  }

  private onTabMessage(data: unknown): void {
    const message = data as { type?: unknown; status?: unknown; checkedAt?: unknown } | null;
    if (message?.type === 'LOGOUT') {
      this.applyRemoteSignOut();
      return;
    }
    if (message?.type !== 'SESSION_STATUS') return;
    const status = this.normalizeSessionStatus(message.status);
    const checkedAt = Number(message.checkedAt);
    // Ignore malformed or future-dated answers, and answers older than ours.
    if (!Number.isFinite(checkedAt) || checkedAt > Date.now() + 1_000 || checkedAt <= this.sessionStatusCheckedAt) return;
    this.storeSessionStatus(status, Math.min(checkedAt, Date.now()));
    if (!status.authenticated && this.lastAuthenticated) this.applyRemoteSignOut();
  }

  /** Another tab signed out, or its check found the Identity session gone. */
  private applyRemoteSignOut(): void {
    this.invalidateSessionStatus();
    this.lastAuthenticated = false;
    this.authenticatedSubject.next(false);
    this.oidcSecurityService.logoffLocal();
    if (!this.router.url.includes(this.loginRoute)) {
      this.router.navigate([this.loginRoute]);
    }
  }

  private broadcastLogout(): void {
    this.postToTabs({ type: 'LOGOUT' });
  }

  private postToTabs(message: object): void {
    try {
      if (this.authChannel) {
        this.authChannel.postMessage(message);
        return;
      }
      const channel = new BroadcastChannel(this.authChannelName);
      channel.postMessage(message);
      channel.close();
    } catch {
      /* BroadcastChannel not supported */
    }
  }

  /**
   * Revocation check. One visible tab per origin holds the leader lock (Web
   * Locks) and polls every `sessionMonitorIntervalMs` (10 s); its answers
   * reach the other tabs over the auth channel. A follower checks on its own
   * only when no answer arrived for two intervals. Without Web Locks every
   * visible tab polls, as before. Tabs also re-check when they become
   * visible or the browser comes back online.
   */
  private startSsoSessionMonitor(): void {
    this.monitorSubscription = timer(this.sessionMonitorInitialDelayMs, this.sessionMonitorIntervalMs)
      .pipe(exhaustMap(() => this.shouldPollOnTick() ? this.checkSessionNow() : EMPTY))
      .subscribe();

    if (typeof document !== 'undefined') {
      const onVisibilityChange = () => {
        this.updateLeadership();
        if (!this.isDocumentHidden()) this.recheckSessionStatus();
      };
      document.addEventListener('visibilitychange', onVisibilityChange);
      this.removeListeners.push(() => document.removeEventListener('visibilitychange', onVisibilityChange));
    }
    if (typeof window !== 'undefined') {
      const onOnline = () => this.recheckSessionStatus();
      window.addEventListener('online', onOnline);
      this.removeListeners.push(() => window.removeEventListener('online', onOnline));
    }
    this.updateLeadership();
  }

  private shouldPollOnTick(): boolean {
    if (!this.lastAuthenticated || this.isDocumentHidden()) return false;
    // The leader (or every tab, without Web Locks) checks on every tick, so a
    // revoked session is still seen within one interval.
    if (this.leader || !this.lockManager()) return true;
    // Follower: fall back to its own check when the leader went quiet.
    return Date.now() - this.sessionStatusCheckedAt >= this.sessionMonitorIntervalMs * 2;
  }

  /** Re-check on focus/online, unless a check has only just finished. */
  private recheckSessionStatus(): void {
    if (this.disposed || !this.lastAuthenticated || this.isDocumentHidden()) return;
    if (Date.now() - this.sessionStatusCheckedAt < SESSION_RECHECK_MIN_AGE_MS) return;
    this.checkSessionNow().subscribe();
  }

  private checkSessionNow(): Observable<IdentitySessionStatus> {
    return this.getSessionStatus({ forceRefresh: true }).pipe(
      tap((status) => {
        if (!status.authenticated && this.lastAuthenticated) this.forceLocalLogout();
      }),
      // A network failure is not proof of revocation (same as before): keep
      // the session and retry on the next tick. API calls still fail on 401.
      catchError(() => EMPTY),
    );
  }

  private updateLeadership(): void {
    const locks = this.lockManager();
    if (!locks || this.disposed) return;
    if (this.isDocumentHidden()) {
      // Hidden tabs hand leadership to a visible one.
      this.leaveLeaderElection();
      return;
    }
    if (this.leader || this.leadershipRequest) return;
    const request = new AbortController();
    this.leadershipRequest = request;
    locks
      .request(this.leaderLockName, { signal: request.signal }, () => new Promise<void>((release) => {
        if (this.leadershipRequest === request) this.leadershipRequest = undefined;
        if (this.disposed) {
          release();
          return;
        }
        this.leader = true;
        this.releaseLeadership = () => {
          this.leader = false;
          this.releaseLeadership = undefined;
          release();
        };
        // Taking over (e.g. the previous leader closed or was hidden): check
        // at once when the last answer is already an interval old.
        if (Date.now() - this.sessionStatusCheckedAt >= this.sessionMonitorIntervalMs) {
          this.recheckSessionStatus();
        }
      }))
      .catch(() => {
        /* aborted while queued */
      })
      .finally(() => {
        if (this.leadershipRequest === request) this.leadershipRequest = undefined;
      });
  }

  private leaveLeaderElection(): void {
    this.leadershipRequest?.abort();
    this.leadershipRequest = undefined;
    this.releaseLeadership?.();
  }

  private lockManager(): LockManager | undefined {
    if (typeof navigator === 'undefined') return undefined;
    const locks = (navigator as Navigator & { locks?: LockManager }).locks;
    return locks && typeof locks.request === 'function' ? locks : undefined;
  }

  private isDocumentHidden(): boolean {
    return typeof document !== 'undefined' && document.visibilityState === 'hidden';
  }

  private storeSessionStatus(status: IdentitySessionStatus, checkedAt: number): void {
    this.sessionStatusCheckedAt = checkedAt;
    this.sessionStatusSubject.next(status);
  }

  /** Only `authenticated === true` counts as signed in. */
  private normalizeSessionStatus(value: unknown): IdentitySessionStatus {
    const raw = (value ?? {}) as { authenticated?: unknown; userName?: unknown; portalClass?: unknown };
    const status: IdentitySessionStatus = { authenticated: raw.authenticated === true };
    if (typeof raw.userName === 'string') status.userName = raw.userName;
    if (typeof raw.portalClass === 'string') status.portalClass = raw.portalClass;
    return status;
  }

  private exchangeBffSession(): Observable<void> {
    // Several bootstrap paths can observe the Identity cookie at the same
    // time (initial checkAuth, callback handling and the route guard). A
    // session exchange rotates hishop_sid, so concurrent exchanges can race:
    // the later request deletes the first session while its Set-Cookie can
    // arrive first, leaving the browser with a stale cookie and downstream
    // APIs returning 401. Share one in-flight exchange across all callers.
    if (!this.exchangeBffSessionInFlight$) {
      const body = this.bffClientId ? { clientId: this.bffClientId } : {};
      this.exchangeBffSessionInFlight$ = this.http.post<void>(this.sessionExchangeUrl, body, { withCredentials: true }).pipe(
        map(() => void 0),
        catchError((error: unknown) => {
          // A restarted Identity service can invalidate development tokens (or
          // a revoked session can reach this path). Never leave the UI marked
          // authenticated while every API request is guaranteed to return 401.
          if (error instanceof HttpErrorResponse && error.status === 403) {
            // The authenticated Identity account may not use this portal client
            // (for example, a HQ or tech account opening the manufacturing
            // console). Sign out of this app only and stop retrying. Never call
            // /auth/logout here: it ends the shared Identity session and signs
            // the user out of every other portal open in the browser.
            this.denyPortalAccess();
          } else if (error instanceof HttpErrorResponse && error.status === 401) {
            // The Identity session itself is gone or revoked: end it everywhere.
            this.logout();
          }
          // Preserve the failure so the surrounding auth flow publishes
          // `false`; swallowing a 401 here made the caller continue with
          // `map(() => true)` and left the UI authenticated while every API
          // request was rejected.
          return throwError(() => error);
        }),
        finalize(() => {
          this.exchangeBffSessionInFlight$ = undefined;
        }),
        shareReplay({ bufferSize: 1, refCount: false }),
      );
    }

    return this.exchangeBffSessionInFlight$;
  }

  private requireCompletedMfa(): Observable<boolean> {
    return this.http.get<IdentityMfaStatus>(this.mfaStatusUrl).pipe(
      map((status) => {
        if (!status.requiresMfa) return true;
        this.redirectToMfaChallenge();
        return false;
      }),
      catchError(() => {
        // A token that cannot prove its MFA state must not be promoted to a
        // BFF session. The user can retry through the normal OIDC flow.
        this.forceLocalLogout();
        return of(false);
      }),
    );
  }

  private forceLocalLogout(): void {
    this.invalidateSessionStatus();
    this.markSsoLogout();
    this.broadcastLogout();
    sessionStorage.removeItem(RETURN_URL_KEY);
    if (!this.bffOnly) this.oidcSecurityService.logoffLocal();
    this.lastAuthenticated = false;
    this.authenticatedSubject.next(false);
    if (!this.router.url.includes(this.loginRoute)) {
      this.router.navigate([this.loginRoute]);
    }
  }

  private denyPortalAccess(): void {
    this.invalidateSessionStatus();
    this.portalAccessDeniedSubject.next(true);
    this.clearSsoLoginInProgress();
    sessionStorage.removeItem(RETURN_URL_KEY);
    if (!this.bffOnly) this.oidcSecurityService.logoffLocal();
    this.lastAuthenticated = false;
    this.authenticatedSubject.next(false);
    if (!this.router.url.includes(this.loginRoute)) {
      this.router.navigate([this.loginRoute]);
    }
  }

  private redirectToMfaChallenge(): void {
    // Keep the server identity cookie so /connect/authorize can resolve the
    // pending account and redirect to its shared /Account/Mfa page. A local
    // logout alone leaves Angular on /auth/login with no visible MFA step.
    this.invalidateSessionStatus();
    this.markSsoLogout();
    this.lastAuthenticated = false;
    this.authenticatedSubject.next(false);
    this.oidcSecurityService.authorize();
  }

  private markSsoLogout(): void {
    sessionStorage.setItem(SSO_SUPPRESSED_UNTIL_KEY, String(Date.now() + 10000));
  }

  private isSsoSuppressed(): boolean {
    const until = Number(sessionStorage.getItem(SSO_SUPPRESSED_UNTIL_KEY) ?? 0);
    return Date.now() < until;
  }

  private markSsoLoginInProgress(): void {
    this.ssoLoginInProgress = true;
    sessionStorage.setItem(SSO_LOGIN_IN_PROGRESS_KEY, String(Date.now() + 15000));
  }

  private clearSsoLoginInProgress(): void {
    sessionStorage.removeItem(SSO_LOGIN_IN_PROGRESS_KEY);
    this.ssoLoginInProgress = false;
  }

  private isSsoLoginInProgress(): boolean {
    const until = Number(sessionStorage.getItem(SSO_LOGIN_IN_PROGRESS_KEY) ?? 0);
    return this.ssoLoginInProgress || Date.now() < until;
  }

  private isAuthCallbackRoute(): boolean {
    return window.location.pathname.includes('/auth/callback');
  }

  private safeReturnUrl(value: string | null | undefined): string | null {
    if (!value || typeof window === 'undefined') return null;
    try {
      const decoded = decodeURIComponent(value).trim();
      if (!decoded.startsWith('/') || decoded.startsWith('//') || decoded.includes('\\') || /[\u0000-\u001f]/.test(decoded)) return null;
      const url = new URL(decoded, window.location.origin);
      if (url.origin !== window.location.origin) return null;
      return `${url.pathname}${url.search}${url.hash}`;
    } catch {
      return null;
    }
  }

  private completeCheckAuthInit(): void {
    this.checkAuthInit$.next();
    this.checkAuthInit$.complete();
  }
}
