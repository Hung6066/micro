using His.Hope.Infrastructure.DataLifecycle;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

public sealed class ManufacturingAuditSaveChangesInterceptor(IHttpContextAccessor httpContextAccessor) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        EnforceTenantIntegrity(eventData.Context);
        AppendAuditEvents(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        EnforceTenantIntegrity(eventData.Context);
        AppendAuditEvents(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>
    /// ADR 019 P0: every added or modified tenant-scoped row must carry a tenant key, and
    /// when the unit of work runs for a tenant (HTTP request scope or an explicit
    /// <see cref="His.Hope.AspNetCore.Tenancy.HisHopeTenantScope"/> in background work) the
    /// row must belong to that tenant. Work without a current tenant (startup seeding,
    /// connection-wide automation) only gets the non-empty check.
    /// </summary>
    private void EnforceTenantIntegrity(DbContext? context)
    {
        if (context is not ManufacturingDbContext)
            return;

        string? currentTenant = null;
        var currentTenantResolved = false;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) ||
                entry.Metadata.FindProperty("TenantKey") is null)
                continue;

            var tenantKey = entry.Property("TenantKey").CurrentValue as string;
            if (string.IsNullOrWhiteSpace(tenantKey))
                throw new ManufacturingTenantIntegrityException(
                    $"tenant_key_required: {entry.Metadata.ClrType.Name} cannot be saved without a tenant key.");

            if (!currentTenantResolved)
            {
                currentTenant = ManufacturingTenantGuard.CurrentTenant(httpContextAccessor.HttpContext?.RequestServices);
                currentTenantResolved = true;
            }

            if (currentTenant is not null &&
                !string.Equals(tenantKey.Trim(), currentTenant.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new ManufacturingTenantIntegrityException(
                    $"tenant_key_mismatch: {entry.Metadata.ClrType.Name} belongs to a different tenant than the current tenant context.");
        }
    }

    private void AppendAuditEvents(DbContext? context)
    {
        if (context is not ManufacturingDbContext db)
            return;

        var pendingChanges = context.ChangeTracker.Entries()
            .Where(entry => entry.Entity is not ManufacturingAuditEventEntity)
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .Where(entry => entry.Metadata.FindProperty("TenantKey") is not null)
            .ToArray();

        foreach (var entry in pendingChanges)
        {
            var tenantKey = entry.Property("TenantKey").CurrentValue as string;
            if (string.IsNullOrWhiteSpace(tenantKey))
                continue;

            var id = entry.Metadata.FindPrimaryKey()?.Properties.Count == 1
                ? entry.Property(entry.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue
                : null;
            if (id is not Guid entityId)
                continue;

            var isDeleted = entry.Metadata.FindProperty("IsDeleted") is not null
                && entry.Property("IsDeleted").CurrentValue as bool? == true;
            var action = isDeleted ? "Deleted" : entry.State == EntityState.Added ? ManufacturingStatusCodes.Created : "Updated";
            var actor = ResolveActor(entry);
            var changedProperties = string.Join(",", entry.Properties
                .Where(property => entry.State == EntityState.Added || property.IsModified)
                .Select(property => property.Metadata.Name)
                .Where(name => !string.Equals(name, "UpdatedAt", StringComparison.Ordinal))
                .Take(20));

            db.AuditEvents.Add(new ManufacturingAuditEventEntity
            {
                Id = Guid.NewGuid(),
                TenantKey = tenantKey.Trim(),
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = entityId,
                Action = action,
                Actor = actor,
                Details = string.IsNullOrWhiteSpace(changedProperties) ? "state_changed" : changedProperties,
                OccurredAt = DateTimeOffset.UtcNow
            });
        }
    }

    private string ResolveActor(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        return httpContextAccessor.HttpContext?.User.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject)?.Value
            ?? entry.Property("UpdatedBy").CurrentValue as string
            ?? entry.Property("CreatedBy").CurrentValue as string
            ?? "system";
    }
}

/// <summary>A tenant-scoped row failed the tenant integrity check before saving.</summary>
public sealed class ManufacturingTenantIntegrityException(string message) : InvalidOperationException(message);
