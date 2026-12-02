using His.Hope.AspNetCore.Tenancy;

/// <summary>
/// Fail-closed tenant checks for the manufacturing data plane (ADR 019, P0).
/// Store methods never treat a missing tenant as "all tenants".
/// </summary>
public static class ManufacturingTenantGuard
{
    public static string Require(string? tenantKey, string paramName = "tenantKey")
    {
        if (string.IsNullOrWhiteSpace(tenantKey))
            throw new ArgumentException("A non-empty tenant key is required.", paramName);
        return tenantKey;
    }

    /// <summary>
    /// The tenant that the current unit of work runs for, when one is set: the request
    /// tenant scope for HTTP requests, or an explicit <see cref="HisHopeTenantScope.Begin"/>
    /// in background work. Returns <c>null</c> when no tenant is in scope.
    /// </summary>
    public static string? CurrentTenant(IServiceProvider? requestServices = null)
    {
        if (!string.IsNullOrWhiteSpace(HisHopeTenantScope.Current))
            return HisHopeTenantScope.Current;
        var context = requestServices?.GetService(typeof(IHisHopeTenantContext)) as IHisHopeTenantContext;
        return context is { HasTenant: true } ? context.TenantKey : null;
    }
}
