import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { of, Subject, throwError } from 'rxjs';
import { HisHopeAuthCoordinator } from './his-hope-auth-coordinator';

describe('HisHopeAuthCoordinator', () => {
  beforeEach(() => {
    sessionStorage.clear();
  });

  afterEach(() => {
    sessionStorage.clear();
  });

  function bffLoginCoordinator(post: jasmine.Spy) {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: false })),
      post,
    } as unknown as HttpClient;
    const router = { url: '/auth/login', navigate: jasmine.createSpy('navigate') } as unknown as Router;
    const coordinator = new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: 'https://identity.example.test/api/v1/auth/session-status',
      bffOnly: true,
    });
    const assign = spyOn(coordinator as unknown as { assignLocation(url: string): void }, 'assignLocation');
    return { coordinator, assign };
  }

  it('pushes the sign-in request and opens /Account/Login with only the opaque id', () => {
    const post = jasmine.createSpy('post').and.returnValue(of({ loginRequest: 'AbCdEfGhIjKlMnOpQrStUv_-0123456789' }));
    const { coordinator, assign } = bffLoginCoordinator(post);

    coordinator.login('/orders');

    expect(post).toHaveBeenCalledWith(
      'https://identity.example.test/api/v1/auth/login-requests',
      { returnUrl: `${window.location.origin}/auth/login?returnUrl=${encodeURIComponent('/orders')}` },
      { withCredentials: true },
    );
    const target = new URL(assign.calls.mostRecent().args[0]);
    expect(`${target.origin}${target.pathname}`).toBe('https://identity.example.test/Account/Login');
    expect(target.search).toBe('?login_request=AbCdEfGhIjKlMnOpQrStUv_-0123456789');
    expect(target.searchParams.get('login_request')).toBe('AbCdEfGhIjKlMnOpQrStUv_-0123456789');
  });

  it('falls back to the plain login URL when the push fails or returns no valid id', () => {
    for (const response of [
      throwError(() => new HttpErrorResponse({ status: 404, statusText: 'Not Found' })),
      of({ loginRequest: '<script>' }),
    ]) {
      const { coordinator, assign } = bffLoginCoordinator(jasmine.createSpy('post').and.returnValue(response));
      coordinator.login('/orders');
      const target = new URL(assign.calls.mostRecent().args[0]);
      expect(target.searchParams.get('login_request')).toBeNull();
      expect(target.searchParams.get('returnUrl')).toContain('/auth/login?returnUrl=');
      expect(target.searchParams.get('spaOrigin')).toBe(window.location.origin);
    }
  });

  it('does not publish authenticated when BFF session exchange returns 401', () => {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: true })),
      post: jasmine.createSpy('post').and.returnValue(
        throwError(() => new HttpErrorResponse({ status: 401, statusText: 'Unauthorized' })),
      ),
    } as unknown as HttpClient;
    const router = { url: '/auth/login', navigate: jasmine.createSpy('navigate') } as unknown as Router;
    const states: boolean[] = [];

    new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: '/api/v1/auth/session-status',
      sessionExchangeUrl: '/api/v1/auth/session/exchange',
      logoutUrl: '/api/v1/auth/logout',
      bffOnly: true,
    }).isAuthenticated$.subscribe((state) => states.push(state));

    expect(states).toEqual([false]);
  });

  it('signs out locally but keeps the shared Identity session when the portal client is forbidden', () => {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: true })),
      post: jasmine.createSpy('post').and.returnValue(
        throwError(() => new HttpErrorResponse({ status: 403, statusText: 'Forbidden' })),
      ),
    } as unknown as HttpClient;
    const router = {
      url: '/auth/login',
      navigate: jasmine.createSpy('navigate'),
    } as unknown as Router;

    const coordinator = new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: '/api/v1/auth/session-status',
      sessionExchangeUrl: '/api/v1/auth/session/exchange',
      logoutUrl: '/api/v1/auth/logout',
      bffOnly: true,
    });
    const states: boolean[] = [];
    const denied: boolean[] = [];
    coordinator.isAuthenticated$.subscribe((state) => states.push(state));
    coordinator.portalAccessDenied$.subscribe((value) => denied.push(value));

    expect(http.post).toHaveBeenCalledWith(
      '/api/v1/auth/session/exchange',
      {},
      { withCredentials: true },
    );
    // /auth/logout would end the Identity session for every other portal.
    expect(http.post).not.toHaveBeenCalledWith(
      '/api/v1/auth/logout',
      jasmine.anything(),
      jasmine.anything(),
    );
    expect(states).toEqual([false]);
    expect(denied[denied.length - 1]).toBeTrue();

    // Polling must not replay the forbidden exchange.
    (http.post as jasmine.Spy).calls.reset();
    let result: boolean | undefined;
    coordinator.trySsoLogin().subscribe((value) => (result = value));
    expect(result).toBeFalse();
    expect(http.post).not.toHaveBeenCalled();
  });

  it('exchanges an authenticated BFF cookie after the SSO marker survives the redirect', (done) => {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: true, userName: 'admin' })),
      post: jasmine.createSpy('post').and.returnValue(of(void 0)),
    } as unknown as HttpClient;
    const router = { url: '/auth/login', navigateByUrl: jasmine.createSpy('navigateByUrl') } as unknown as Router;
    sessionStorage.setItem('hishop_sso_login_in_progress_until', String(Date.now() + 60_000));

    const coordinator = new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: '/api/v1/auth/session-status',
      sessionExchangeUrl: '/api/v1/auth/session/exchange',
      logoutUrl: '/api/v1/auth/logout',
      bffClientId: 'customer-factory-x-app',
      bffOnly: true,
    });

    coordinator.trySsoLogin('/dashboard').subscribe((exchanged) => {
      expect(exchanged).toBeTrue();
      expect(http.post).toHaveBeenCalledWith(
        '/api/v1/auth/session/exchange',
        { clientId: 'customer-factory-x-app' },
        { withCredentials: true },
      );
      expect(router.navigateByUrl).toHaveBeenCalledWith('/dashboard');
      sessionStorage.removeItem('hishop_sso_login_in_progress_until');
      done();
    });
  });

  it('does not let a transient logout suppression block BFF exchange', (done) => {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: true })),
      post: jasmine.createSpy('post').and.returnValue(of(void 0)),
    } as unknown as HttpClient;
    const router = { url: '/auth/login', navigateByUrl: jasmine.createSpy('navigateByUrl') } as unknown as Router;
    sessionStorage.setItem('hishop_sso_suppressed_until', String(Date.now() + 60_000));

    const coordinator = new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: '/api/v1/auth/session-status',
      sessionExchangeUrl: '/api/v1/auth/session/exchange',
      logoutUrl: '/api/v1/auth/logout',
      bffOnly: true,
    });

    coordinator.trySsoLogin('/dashboard').subscribe((exchanged) => {
      expect(exchanged).toBeTrue();
      expect(http.post).toHaveBeenCalledWith(
        '/api/v1/auth/session/exchange',
        {},
        { withCredentials: true },
      );
      done();
    });
  });

  it('shares concurrent BFF exchanges so session rotation cannot leave a stale cookie', (done) => {
    const oidc = { logoffLocal: jasmine.createSpy('logoffLocal') } as unknown as OidcSecurityService;
    const exchange$ = new Subject<void>();
    const http = {
      get: jasmine.createSpy('get').and.returnValue(of({ authenticated: false })),
      post: jasmine.createSpy('post').and.returnValue(exchange$),
    } as unknown as HttpClient;
    const router = { url: '/dashboard', navigate: jasmine.createSpy('navigate') } as unknown as Router;
    const coordinator = new HisHopeAuthCoordinator(oidc, http, router, {
      defaultReturnUrl: '/dashboard',
      sessionStatusUrl: '/api/v1/auth/session-status',
      sessionExchangeUrl: '/api/v1/auth/session/exchange',
      logoutUrl: '/api/v1/auth/logout',
      bffOnly: true,
    });

    const first = coordinator.refreshAccessToken().subscribe(result => expect(result).toBeTrue());
    const second = coordinator.refreshAccessToken().subscribe(result => expect(result).toBeTrue());
    expect(http.post).toHaveBeenCalledTimes(1);
    exchange$.next();
    exchange$.complete();
    setTimeout(() => {
      first.unsubscribe();
      second.unsubscribe();
      done();
    }, 0);
  });
});
