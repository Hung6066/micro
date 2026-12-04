using System.Text.Json;

namespace His.Hope.IdentityService.Application.Security;

/// <summary>
/// Whether a support elevation lets this operator write from <c>sourceTenant</c> into <c>targetTenant</c> with
/// every one of <c>permissions</c> right now. Same rule as IdentityService's own SupportElevationGuard, for
/// services that receive the elevation id in a header (CommerceService) and ask IdentityService to check it.
/// </summary>
public static class SupportElevationVerification
{
    public static bool Approves(
        string status,
        Guid elevationOperatorUserId,
        DateTime expiresAtUtc,
        string elevationSourceTenant,
        string elevationTargetTenant,
        string permissionsJson,
        string approvedStatus,
        Guid operatorUserId,
        string sourceTenant,
        string targetTenant,
        IReadOnlyCollection<string> permissions,
        DateTime nowUtc)
    {
        if (operatorUserId == Guid.Empty || elevationOperatorUserId != operatorUserId) return false;
        if (!string.Equals(status, approvedStatus, StringComparison.Ordinal) || expiresAtUtc <= nowUtc) return false;
        if (!string.Equals(elevationSourceTenant, sourceTenant, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(elevationTargetTenant, targetTenant, StringComparison.OrdinalIgnoreCase)) return false;
        if (permissions.Count == 0) return false;
        string[] granted;
        try
        {
            granted = JsonSerializer.Deserialize<string[]>(permissionsJson) ?? [];
        }
        catch (JsonException)
        {
            return false;
        }
        return permissions.All(permission => granted.Contains(permission, StringComparer.OrdinalIgnoreCase));
    }
}
