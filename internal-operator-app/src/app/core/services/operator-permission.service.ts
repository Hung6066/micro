import { Injectable, inject, signal } from "@angular/core";
import { HttpClient } from "@angular/common/http";
import { Observable, catchError, map, of, shareReplay } from "rxjs";
import { environment } from "../../../environments/environment";

/**
 * The signed-in user's permission codes, read once from the BFF (`/api/v1/auth/me`).
 * Used to hide actions the user cannot perform. The server enforces every permission anyway
 * (ManufacturingWritePermissions), so until the list loads, or if it cannot load, actions stay
 * visible and the API answers 403 instead of the UI guessing.
 */
@Injectable({ providedIn: "root" })
export class OperatorPermissionService {
  private readonly http = inject(HttpClient);
  private readonly codes = signal<ReadonlySet<string> | null>(null);
  private pending: Observable<void> | null = null;

  /** True once the permission list has loaded. */
  readonly loaded = () => this.codes() !== null;

  load(): void {
    this.ensureLoaded().subscribe();
  }

  /** Completes once the list has loaded, or once loading failed (then a later call retries). */
  ensureLoaded(): Observable<void> {
    if (this.codes() !== null) return of(undefined);
    this.pending ??= this.http
      .get<{ permissions?: string[] }>(`${environment.authApiUrl}/me`)
      .pipe(
        catchError(() => of(null)),
        map((me) => {
          if (me?.permissions) this.codes.set(new Set(me.permissions));
          else this.pending = null; // allow a later retry
        }),
        shareReplay(1),
      );
    return this.pending;
  }

  /** True when the user holds the permission, or while the list is unknown. */
  can(code: string): boolean {
    const codes = this.codes();
    return codes === null || codes.has(code);
  }

  /** True when the user holds at least one of the permissions, or while the list is unknown. */
  canAny(codes: readonly string[]): boolean {
    return codes.length === 0 || codes.some((code) => this.can(code));
  }
}

/** Manufacturing permission codes, mirroring HisHopePermissions.Manufacturing on the server. */
export const MfgPermission = {
  productionExecute: "manufacturing.production.execute",
  productionPlan: "manufacturing.production.plan",
  qualityInspect: "manufacturing.quality.inspect",
  qualityApprove: "manufacturing.quality.approve",
  recipeManage: "manufacturing.recipe.manage",
  recipeApprove: "manufacturing.recipe.approve",
  specificationApprove: "manufacturing.specification.approve",
  maintenanceManage: "manufacturing.maintenance.manage",
  maintenanceComplete: "manufacturing.maintenance.complete",
  masterDataManage: "manufacturing.masterdata.manage",
  uomManage: "manufacturing.uom.manage",
  inventoryManage: "manufacturing.inventory.manage",
  procurementManage: "manufacturing.procurement.manage",
  procurementApprove: "manufacturing.procurement.approve",
  planningManage: "manufacturing.planning.manage",
  auditRead: "manufacturing.audit.read",
  usersRead: "admin.users.read",
} as const;
