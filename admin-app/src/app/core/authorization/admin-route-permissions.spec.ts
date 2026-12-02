import { routes } from "../../app.routes";
import {
  ADMIN_ROUTE_READ_PERMISSIONS,
  resolveAdminRoutePermission,
} from "./admin-route-permissions";

describe("admin route read permissions", () => {
  it("gates the Risk page like the other IAM pages (super admin is enforced server-side)", () => {
    expect(resolveAdminRoutePermission("iam/risk")).toBe("admin.roles.read");
  });

  it("lists database access explicitly as open to every operator admin", () => {
    expect(Object.prototype.hasOwnProperty.call(ADMIN_ROUTE_READ_PERMISSIONS, "iam/db-access")).toBeTrue();
    expect(ADMIN_ROUTE_READ_PERMISSIONS["iam/db-access"]).toBeNull();
    expect(resolveAdminRoutePermission("iam/db-access")).toBeUndefined();
    expect(resolveAdminRoutePermission("iam/db-access/console/:grantId")).toBeUndefined();
  });

  it("returns undefined for a route that is not listed", () => {
    expect(resolveAdminRoutePermission("dashboard")).toBeUndefined();
  });

  it("maps every iam/* route of the app, so none is open by omission", () => {
    const iamPaths = routes
      .map((route) => route.path ?? "")
      .filter((path) => path.startsWith("iam/") && !routes.find((route) => route.path === path)?.redirectTo);
    const unmapped = iamPaths.filter(
      (path) => !Object.prototype.hasOwnProperty.call(ADMIN_ROUTE_READ_PERMISSIONS, path),
    );

    expect(unmapped).toEqual([]);
  });
});
