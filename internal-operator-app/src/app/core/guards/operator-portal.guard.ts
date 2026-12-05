import { inject } from "@angular/core";
import { CanActivateFn, Router } from "@angular/router";
import { catchError, map, of, take } from "rxjs";
import { AuthService } from "../services/auth.service";

/**
 * Internal operator shells accept only portal_class=operator (ADR 017).
 * Reuses the auth coordinator's cached session status (about 30 s, shared
 * in-flight request) instead of calling session-status on every navigation.
 * Fails closed: an unreadable status sends the user to sign in.
 */
export const operatorPortalGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  return auth.getSessionStatus().pipe(
    take(1),
    map((session) => {
      const portalClass = session.portalClass ?? "operator";
      if (
        portalClass === "customer_operator" ||
        portalClass === "end_user"
      ) {
        return router.parseUrl("/auth/login");
      }
      return true;
    }),
    catchError(() => of(router.parseUrl("/auth/login"))),
  );
};
