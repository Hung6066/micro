namespace His.Hope.IdentityService.Application.Security;

/// <summary>
/// Who may provision buyer accounts: a workload (never a person), from an explicitly allowed client, holding
/// the provisioning scope. An empty allow-list switches the endpoint off.
/// </summary>
public static class BuyerProvisioningCallerRule
{
    public static bool IsAllowed(
        string? principalType,
        string? clientId,
        IEnumerable<string> scopes,
        IReadOnlyCollection<string> allowedClientIds,
        string requiredScope,
        string workloadPrincipalType) =>
        allowedClientIds.Count > 0 &&
        string.Equals(principalType, workloadPrincipalType, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(clientId) &&
        allowedClientIds.Contains(clientId, StringComparer.Ordinal) &&
        scopes.Contains(requiredScope, StringComparer.Ordinal);
}
