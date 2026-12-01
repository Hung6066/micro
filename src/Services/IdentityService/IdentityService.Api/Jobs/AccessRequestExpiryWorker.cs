using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace His.Hope.IdentityService.Api.Jobs;

/// <summary>
/// Ends time-bound access: every minute, removes the roles of approved access requests whose
/// access window has passed (only the roles each request added, see
/// <see cref="AccessRequestGrantService"/>), ends the subject's sessions and audits it. One
/// replica sweeps at a time (Redis lock). Not registered in the Testing environment; tests call
/// <see cref="AccessRequestGrantService.RevokeExpiredAsync"/> directly.
/// </summary>
public sealed class AccessRequestExpiryWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SweepLockTtl = TimeSpan.FromMinutes(5);
    public const string SweepLockKey = "identity:access-request-expiry:sweep";
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IdentityRedisLock _distributedLock;
    private readonly ILogger<AccessRequestExpiryWorker> _logger;

    public AccessRequestExpiryWorker(
        IServiceScopeFactory scopeFactory,
        IdentityRedisLock distributedLock,
        ILogger<AccessRequestExpiryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _distributedLock = distributedLock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Access request expiry worker started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RevokeExpiredAsync(stoppingToken);
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Access request expiry sweep failed");
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
    }

    public async Task<int> RevokeExpiredAsync(CancellationToken ct)
    {
        await using var sweepLease = await _distributedLock.TryAcquireAsync(SweepLockKey, SweepLockTtl);
        if (sweepLease is null)
        {
            _logger.LogDebug("Access request expiry sweep is already running on another replica");
            return 0;
        }

        using var scope = _scopeFactory.CreateScope();
        var grants = scope.ServiceProvider.GetRequiredService<AccessRequestGrantService>();
        var revoked = await grants.RevokeExpiredAsync(DateTime.UtcNow, ct);
        if (revoked > 0)
            _logger.LogInformation("Revoked {Count} expired access request grant(s)", revoked);
        return revoked;
    }
}
