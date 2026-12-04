using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace His.Hope.ContentService.Infrastructure;

/// <summary>
/// Readiness check of the Content database (plan 3.3). The context is created through the
/// tenant-aware factory; ContentDbContext itself is not registered in DI, so
/// <c>AddDbContextCheck&lt;ContentDbContext&gt;</c> cannot resolve it.
/// </summary>
public sealed class ContentDatabaseHealthCheck(IDbContextFactory<ContentDbContext> dbContextFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Content database is not reachable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Content database health check failed.", exception);
        }
    }
}
