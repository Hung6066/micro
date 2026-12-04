import { inject } from "@angular/core";
import { CanActivateFn, Router } from "@angular/router";
import { map } from "rxjs";
import { OperatorPermissionService } from "../services/operator-permission.service";

/** Commerce permission codes, mirroring HisHopePermissions.Commerce on the server. */
export const CommercePermission = {
  ordersView: "commerce.orders.view",
  ordersUpdate: "commerce.orders.update",
  rfqView: "commerce.rfq.view",
  rfqRespond: "commerce.rfq.respond",
} as const;

/**
 * Opens a page only for users holding at least one of `codes`; others go to the dashboard
 * instead of a page whose every call answers 403. If the permission list cannot load the page
 * opens (the server enforces every permission anyway).
 */
export function requirePermission(...codes: string[]): CanActivateFn {
  return () => {
    const permissions = inject(OperatorPermissionService);
    const router = inject(Router);
    return permissions.ensureLoaded().pipe(
      map(() => (permissions.canAny(codes) ? true : router.parseUrl("/dashboard"))),
    );
  };
}
