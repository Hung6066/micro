using His.Hope.CommerceService.Application.Organizations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>
/// Cancels company orders that waited for approval longer than 7 days (docs/architecture/nacoms-manufacturing/
/// 11-cong-ty-buyer.vi.md, section 6). Runs every <c>Commerce:Organizations:ApprovalExpiryMinutes</c> (default 15);
/// <c>Commerce:Organizations:ApprovalExpiryEnabled=false</c> turns it off.
/// </summary>
public sealed class CommerceApprovalExpiryWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<CommerceApprovalExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Commerce:Organizations:ApprovalExpiryEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Commerce:Organizations:ApprovalExpiryMinutes", 15), 1, 1440));
        // Scanned one by one in their own tenant scope, so the job keeps working once RLS is enforced.
        var tenants = configuration.GetSection("Commerce:Organizations:ApprovalExpiryTenants").Get<string[]>() is { Length: > 0 } configured
            ? configured
            : [configuration["Commerce:BuyerInvitations:BuyerTenantKey"] is { Length: > 0 } buyerTenant ? buyerTenant : "manufacturing"];
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                if (scope.ServiceProvider.GetService<ICommerceOrderApprovalPersistence>() is PostgresCommerceOrderApprovalPersistence approvals)
                {
                    var expired = await approvals.ExpireOverdueAsync(DateTimeOffset.UtcNow, cancellationToken: stoppingToken, tenantKeys: tenants);
                    if (expired > 0)
                        logger.LogInformation("Cancelled {Count} order(s) that waited for approval longer than {Days} days", expired, CommerceApprovalRules.Expiry.TotalDays);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Approval expiry run failed; retrying next interval");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
