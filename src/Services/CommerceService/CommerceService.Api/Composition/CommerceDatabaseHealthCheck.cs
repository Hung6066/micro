using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Readiness check of the Commerce database (plan 3.3). Healthy without a database when the
/// service runs with in-memory persistence (tests, local demos), where no context factory is registered.
/// </summary>
internal sealed class CommerceDatabaseHealthCheck(IServiceProvider services) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var factory = services.GetService<IDbContextFactory<CommerceDbContext>>();
        if (factory is null) return HealthCheckResult.Healthy("In-memory persistence; no database to check.");
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Commerce database is not reachable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Commerce database health check failed.", exception);
        }
    }
}
