using His.Hope.AspNetCore.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace His.Hope.ContentService.Infrastructure;

/// <summary>
/// Fail-closed tenant checks for the Content data plane (ADR 019 P0). Store methods never treat
/// a missing tenant as "all tenants".
/// </summary>
public static class ContentTenantGuard
{
    public static string Require(string? tenantKey, string paramName = "tenantKey")
    {
        if (string.IsNullOrWhiteSpace(tenantKey))
            throw new ArgumentException("A non-empty tenant key is required.", paramName);
        return tenantKey.Trim();
    }

    /// <summary>
    /// The tenant the current unit of work runs for: an explicit <see cref="HisHopeTenantScope"/>
    /// (requests, public endpoints, seeding) or the request tenant context. <c>null</c> when none.
    /// </summary>
    public static string? CurrentTenant(IServiceProvider? requestServices = null)
    {
        if (!string.IsNullOrWhiteSpace(HisHopeTenantScope.Current))
            return HisHopeTenantScope.Current;
        var context = requestServices?.GetService<IHisHopeTenantContext>();
        return context is { HasTenant: true } ? context.TenantKey : null;
    }
}

/// <summary>A tenant-scoped Content row failed the tenant integrity check before saving.</summary>
public sealed class ContentTenantIntegrityException(string message) : InvalidOperationException(message);

/// <summary>
/// ADR 019 P0 save-changes integrity check: every added or modified row with a <c>TenantKey</c>
/// must carry one, and when the unit of work runs for a tenant the row must belong to it.
/// </summary>
public sealed class ContentTenantIntegrityInterceptor(IHttpContextAccessor httpContextAccessor) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Enforce(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Enforce(eventData.Context);
        return ValueTask.FromResult(result);
    }

    internal void Enforce(DbContext? context)
    {
        if (context is null)
            return;

        string? currentTenant = null;
        var resolved = false;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) ||
                entry.Metadata.FindProperty("TenantKey") is null)
                continue;

            var tenantKey = entry.Property("TenantKey").CurrentValue as string;
            if (string.IsNullOrWhiteSpace(tenantKey))
                throw new ContentTenantIntegrityException(
                    $"tenant_key_required: {entry.Metadata.ClrType.Name} cannot be saved without a tenant key.");

            if (!resolved)
            {
                currentTenant = ContentTenantGuard.CurrentTenant(httpContextAccessor.HttpContext?.RequestServices);
                resolved = true;
            }

            if (currentTenant is not null &&
                !string.Equals(tenantKey.Trim(), currentTenant.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new ContentTenantIntegrityException(
                    $"tenant_key_mismatch: {entry.Metadata.ClrType.Name} belongs to a different tenant than the current tenant context.");
        }
    }
}
