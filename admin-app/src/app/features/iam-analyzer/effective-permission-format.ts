import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import {
  IamEffectivePermissionRemoval,
  IamEffectivePermissionSource,
} from "../../core/contracts/iam.contracts";

type Translate = Pick<HisHopeI18nService, "t">;

/** "Role Clinician", "Permission set Ward via group Night shift", "Break-glass #1a2b3c4d". */
export function describePermissionSource(i18n: Translate, source: IamEffectivePermissionSource): string {
  switch (source.kind) {
    case "role":
      return i18n.t("admin.permissionSourceRole", "Role {{name}}", { name: source.name });
    case "permission-set":
      return source.viaGroupName || source.viaGroupId
        ? i18n.t("admin.permissionSourceSetViaGroup", "Permission set {{name}} via group {{group}}", {
            name: source.name,
            group: source.viaGroupName || source.viaGroupId || "",
          })
        : i18n.t("admin.permissionSourceSetDirect", "Permission set {{name}} (assigned directly)", { name: source.name });
    case "break-glass":
      return i18n.t("admin.permissionSourceBreakGlass", "Break-glass #{{id}}", { id: shortId(source.id) });
    default:
      return `${source.kind} ${source.name}`.trim();
  }
}

export function describePermissionSources(i18n: Translate, sources: IamEffectivePermissionSource[] | undefined): string {
  return (sources ?? []).map((source) => describePermissionSource(i18n, source)).join("; ");
}

/** Why a granted permission is missing from the token. */
export function describePermissionRemoval(i18n: Translate, removal: IamEffectivePermissionRemoval | undefined): string {
  const boundary = shortId(removal?.boundaryId ?? "");
  switch (removal?.reason) {
    case "boundary":
      return i18n.t("admin.permissionRemovedByBoundary", "Removed by permission boundary #{{id}}", { id: boundary });
    case "malformed-boundary":
      return i18n.t("admin.permissionRemovedByMalformedBoundary", "Permission boundary #{{id}} is malformed, so every permission is denied", { id: boundary });
    case "catalog":
      return i18n.t("admin.permissionRemovedByCatalog", "Not in the permission catalog or an active service namespace");
    case "privileged-identity-boundary":
      return i18n.t("admin.permissionRemovedBySuperAdminBoundary", "Super admin tokens carry control-plane permissions only");
    default:
      return removal?.reason ?? "";
  }
}

function shortId(id: string): string {
  return id.slice(0, 8);
}
