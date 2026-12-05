using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Infrastructure.Accounting;

/// <summary>Runs <see cref="CommerceMisaSync"/> every <c>Commerce:Misa:IntervalSeconds</c> while the integration is on.</summary>
public sealed class CommerceMisaSyncWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<CommerceMisaOptions> options,
    ILogger<CommerceMisaSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the service finish starting (migrations, readiness) first.
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.CurrentValue.Enabled)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    if (scope.ServiceProvider.GetService<CommerceMisaSync>() is { } sync)
                    {
                        var handled = await sync.RunAsync(stoppingToken);
                        if (handled > 0) logger.LogInformation("MISA sync handled {Count} document(s)", handled);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "MISA sync pass failed; retrying next interval");
                }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.IntervalSeconds, 15, 3600)), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
