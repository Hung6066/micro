import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { Observable, Subject, firstValueFrom, of, throwError } from 'rxjs';
import { HisHopeAuthCoordinator, HisHopeAuthOptions, IdentitySessionStatus } from './his-hope-auth-coordinator';

const STATUS_URL = '/api/v1/auth/session-status';
let channelCounter = 0;

interface Harness {
  coordinator: HisHopeAuthCoordinator;
  get: jasmine.Spy;
  post: jasmine.Spy;
  router: { url: string; navigate: jasmine.Spy; navigateByUrl: jasmine.Spy };
  oidc: { logoffLocal: jasmine.Spy; authorize: jasmine.Spy };
}

describe('HisHopeAuthCoordinator session status', () => {
  const created: HisHopeAuthCoordinator[] = [];
  let channelName: string;

  beforeEach(() => {
    sessionStorage.clear();
    channelName = `hishop_auth_spec_${Date.now()}_${channelCounter++}`;
  });

  afterEach(() => {
    for (const coordinator of created.splice(0)) coordinator.dispose();
    sessionStorage.clear();
  });

  function create(
    statusResponse: () => Observable<unknown>,
    options: Partial<HisHopeAuthOptions> = {},
  ): Harness {
    const oidc = {
      logoffLocal: jasmine.createSpy('logoffLocal'),
      authorize: jasmine.createSpy('authorize'),
    };
    const get = jasmine.createSpy('get').and.callFake(() => statusResponse());
    const post = jasmine.createSpy('post').and.returnValue(of(void 0));
    const router = {
      url: '/dashboard',
      navigate: jasmine.createSpy('navigate'),
      navigateByUrl: jasmine.createSpy('navigateByUrl'),
    };
    const coordinator = new HisHopeAuthCoordinator(
      oidc as unknown as OidcSecurityService,
      { get, post } as unknown as HttpClient,
      router as unknown as Router,
      {
        defaultReturnUrl: '/dashboard',
        sessionStatusUrl: STATUS_URL,
        sessionExchangeUrl: '/api/v1/auth/session/exchange',
        logoutUrl: '/api/v1/auth/logout',
        bffOnly: true,
        authChannelName: channelName,
        // Specs that exercise the monitor pass short intervals.
        sessionMonitorInitialDelayMs: 600_000,
        sessionMonitorIntervalMs: 600_000,
        ...options,
      },
    );
    created.push(coordinator);
    spyOn(coordinator as unknown as { assignLocation(url: string): void }, 'assignLocation');
    return { coordinator, get, post, router, oidc };
  }

  function statusCalls(get: jasmine.Spy): number {
    return get.calls.allArgs().filter(([url]) => url === STATUS_URL).length;
  }

  function latest(coordinator: HisHopeAuthCoordinator): IdentitySessionStatus | null {
    let value: IdentitySessionStatus | null = null;
    coordinator.sessionStatus$.subscribe((status) => (value = status)).unsubscribe();
    return value;
  }

  async function waitFor(condition: () => boolean, timeoutMs = 3_000): Promise<void> {
    const started = performance.now();
    while (!condition()) {
      if (performance.now() - started > timeoutMs) throw new Error('condition not met in time');
      await new Promise((resolve) => setTimeout(resolve, 10));
    }
  }

  const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

  describe('cache', () => {
    let now: number;

    beforeEach(() => {
      now = 1_800_000_000_000;
      spyOn(Date, 'now').and.callFake(() => now);
    });

    it('reuses the startup status for 30 s and asks again after the TTL', async () => {
      const { coordinator, get } = create(() => of({ authenticated: true, portalClass: 'operator' }));
      expect(statusCalls(get)).toBe(1);

      now += 29_000;
      expect(await firstValueFrom(coordinator.getSessionStatus())).toEqual({ authenticated: true, portalClass: 'operator' });
      expect(await firstValueFrom(coordinator.getSessionStatus())).toEqual({ authenticated: true, portalClass: 'operator' });
      expect(statusCalls(get)).toBe(1);

      now += 2_000;
      await firstValueFrom(coordinator.getSessionStatus());
      expect(statusCalls(get)).toBe(2);
    });

    it('bypasses the cache when a fresh answer is required', async () => {
      const { coordinator, get } = create(() => of({ authenticated: true }));
      await firstValueFrom(coordinator.getSessionStatus({ forceRefresh: true }));
      expect(statusCalls(get)).toBe(2);
    });

    it('is invalidated by sign-in-required, logout and login', async () => {
      const { coordinator, get } = create(() => of({ authenticated: true }));

      coordinator.handleSessionExpired();
      expect(latest(coordinator)).toBeNull();
      await firstValueFrom(coordinator.getSessionStatus());
      expect(statusCalls(get)).toBe(2);

      coordinator.logout();
      expect(latest(coordinator)).toBeNull();
      await firstValueFrom(coordinator.getSessionStatus());
      expect(statusCalls(get)).toBe(3);

      coordinator.login('/orders');
      expect(latest(coordinator)).toBeNull();
      await firstValueFrom(coordinator.getSessionStatus());
      expect(statusCalls(get)).toBe(4);
    });

    it('treats anything but authenticated === true as signed out', async () => {
      const { coordinator } = create(() => of({ authenticated: 'yes', portalClass: 42 }));
      expect(await firstValueFrom(coordinator.getSessionStatus())).toEqual({ authenticated: false });
    });

    it('never caches an error so callers fail closed and retry', async () => {
      let fail = true;
      const { coordinator, get } = create(() => fail
        ? throwError(() => new HttpErrorResponse({ status: 503 }))
        : of({ authenticated: true }));

      await expectAsync(firstValueFrom(coordinator.getSessionStatus())).toBeRejected();
      expect(latest(coordinator)).toBeNull();
      fail = false;
      expect(await firstValueFrom(coordinator.getSessionStatus())).toEqual({ authenticated: true });
      expect(statusCalls(get)).toBe(3);
    });
  });

  describe('in-flight de-duplication', () => {
    it('shares one request between the startup check and concurrent callers', () => {
      const response$ = new Subject<IdentitySessionStatus>();
      const { coordinator, get } = create(() => response$);
      const answers: IdentitySessionStatus[] = [];

      coordinator.getSessionStatus().subscribe((status) => answers.push(status));
      coordinator.getSessionStatus({ forceRefresh: true }).subscribe((status) => answers.push(status));
      expect(statusCalls(get)).toBe(1);

      response$.next({ authenticated: true, portalClass: 'operator' });
      response$.complete();
      expect(answers).toEqual([
        { authenticated: true, portalClass: 'operator' },
        { authenticated: true, portalClass: 'operator' },
      ]);
      expect(statusCalls(get)).toBe(1);
    });

    it('does not cache an answer that was in flight when the user signed out', () => {
      const response$ = new Subject<IdentitySessionStatus>();
      const { coordinator, get } = create(() => response$);

      coordinator.logout();
      response$.next({ authenticated: true });
      response$.complete();

      expect(latest(coordinator)).toBeNull();
      // The next caller starts a new request rather than joining the old one.
      coordinator.getSessionStatus().subscribe();
      expect(statusCalls(get)).toBe(2);
    });
  });

  describe('leader election', () => {
    const interval = 100;
    const monitor = { sessionMonitorInitialDelayMs: interval, sessionMonitorIntervalMs: interval };

    beforeEach(() => {
      if (!(navigator as Navigator & { locks?: unknown }).locks) pending('Web Locks unavailable');
    });

    it('lets only the leader poll and shares its answers with the other tabs', async () => {
      const leader = create(() => of({ authenticated: true, userName: 'from-leader' }), monitor);
      await waitFor(() => leader.coordinator.isSessionMonitorLeader);
      const follower = create(() => of({ authenticated: true, userName: 'from-follower' }), monitor);
      await sleep(50);
      expect(follower.coordinator.isSessionMonitorLeader).toBeFalse();

      const leaderBefore = statusCalls(leader.get);
      const followerBefore = statusCalls(follower.get);
      await sleep(interval * 5);

      expect(statusCalls(leader.get) - leaderBefore).toBeGreaterThanOrEqual(3);
      expect(statusCalls(follower.get) - followerBefore).toBe(0);
      expect(latest(follower.coordinator)?.userName).toBe('from-leader');
    });

    it('hands leadership over when the leader tab closes', async () => {
      const leader = create(() => of({ authenticated: true }), monitor);
      await waitFor(() => leader.coordinator.isSessionMonitorLeader);
      const follower = create(() => of({ authenticated: true }), monitor);
      await sleep(50);
      expect(follower.coordinator.isSessionMonitorLeader).toBeFalse();

      leader.coordinator.dispose();
      await waitFor(() => follower.coordinator.isSessionMonitorLeader);

      const before = statusCalls(follower.get);
      await sleep(interval * 4);
      expect(statusCalls(follower.get) - before).toBeGreaterThanOrEqual(2);
    });

    it('signs every tab out when the leader finds the session revoked', async () => {
      let revoked = false;
      const leader = create(() => of({ authenticated: !revoked }), monitor);
      await waitFor(() => leader.coordinator.isSessionMonitorLeader);
      const follower = create(() => of({ authenticated: true }), monitor);
      const followerStates: boolean[] = [];
      follower.coordinator.isAuthenticated$.subscribe((state) => followerStates.push(state));
      const followerBefore = statusCalls(follower.get);

      revoked = true;
      await waitFor(() => follower.router.navigate.calls.count() > 0, interval * 4);

      expect(followerStates[followerStates.length - 1]).toBeFalse();
      expect(follower.router.navigate).toHaveBeenCalledWith(['/auth/login']);
      expect(leader.router.navigate).toHaveBeenCalledWith(['/auth/login']);
      // The follower learned it from the leader, not from its own request.
      expect(statusCalls(follower.get)).toBe(followerBefore);
    });

    it('propagates an explicit logout to the other tabs', async () => {
      const first = create(() => of({ authenticated: true }));
      const second = create(() => of({ authenticated: true }));
      const states: boolean[] = [];
      second.coordinator.isAuthenticated$.subscribe((state) => states.push(state));

      first.coordinator.logout();
      await waitFor(() => second.router.navigate.calls.count() > 0);

      expect(states[states.length - 1]).toBeFalse();
      expect(second.router.navigate).toHaveBeenCalledWith(['/auth/login']);
      expect(latest(second.coordinator)).toBeNull();
    });
  });

  describe('visibility and online re-check', () => {
    let now: number;
    let visibility: DocumentVisibilityState;

    beforeEach(() => {
      now = 1_800_000_000_000;
      spyOn(Date, 'now').and.callFake(() => now);
      visibility = 'visible';
      spyOnProperty(document, 'visibilityState', 'get').and.callFake(() => visibility);
    });

    it('asks again when the tab becomes visible, not while it is hidden', () => {
      const { get } = create(() => of({ authenticated: true }));
      expect(statusCalls(get)).toBe(1);

      now += 5_000;
      visibility = 'hidden';
      document.dispatchEvent(new Event('visibilitychange'));
      expect(statusCalls(get)).toBe(1);

      visibility = 'visible';
      document.dispatchEvent(new Event('visibilitychange'));
      expect(statusCalls(get)).toBe(2);
    });

    it('signs out when the session ended while the tab was hidden', () => {
      let authenticated = true;
      const { coordinator, get, router } = create(() => of({ authenticated }));
      const states: boolean[] = [];
      coordinator.isAuthenticated$.subscribe((state) => states.push(state));

      authenticated = false;
      now += 60_000;
      document.dispatchEvent(new Event('visibilitychange'));

      expect(statusCalls(get)).toBe(2);
      expect(states[states.length - 1]).toBeFalse();
      expect(router.navigate).toHaveBeenCalledWith(['/auth/login']);
    });

    it('asks again when the browser comes back online', () => {
      const { get } = create(() => of({ authenticated: true }));
      now += 5_000;
      window.dispatchEvent(new Event('online'));
      expect(statusCalls(get)).toBe(2);
    });

    it('skips the re-check when an answer is only a moment old', () => {
      const { get } = create(() => of({ authenticated: true }));
      now += 500;
      document.dispatchEvent(new Event('visibilitychange'));
      expect(statusCalls(get)).toBe(1);
    });
  });
});
