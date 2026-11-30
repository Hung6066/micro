using System.Text.Json;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Application.HostSecurity;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace His.Hope.IdentityService.Api.DbAccess;

/// <summary>
/// Reads db-access-gateway <c>record:"risk"</c> events from Loki (contract 16.1: risk events are in
/// Loki only), scores each person over <see cref="DbAccessRiskOptions.WindowMinutes"/> and, in Enforce,
/// demands a step-up (3.5) or revokes the person's open grants (3.4). Every decision is one
/// <c>db_access_risk</c> security event (Risk page), recorded once per person, action and window.
/// </summary>
public sealed class DbAccessRiskWorker(
    IServiceScopeFactory scopes,
    ILokiStreamReader loki,
    IOptionsMonitor<DbAccessRiskOptions> options,
    TimeProvider clock,
    ILogger<DbAccessRiskWorker> logger) : BackgroundService
{
    public const string EventType = "db_access_risk";
    public const string Actor = "automated: db access risk";

    public sealed record Outcome(DbAccessUserRisk Risk, string Decision, int RevokedGrants);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = options.CurrentValue;
            try
            {
                if (settings.Mode != DbAccessRiskMode.Off && loki.IsConfigured)
                    await PollAsync(settings, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Fail open like the other risk paths: an unreadable Loki never blocks anyone.
                logger.LogWarning("DB access risk poll failed: {Reason}", exception.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.PollSeconds, 15, 3600)), clock, stoppingToken);
        }
    }

    private async Task PollAsync(DbAccessRiskOptions settings, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lines = await loki.ReadStreamsAsync(settings.Tenant, settings.LogQl,
            now.AddMinutes(-Math.Clamp(settings.WindowMinutes, 5, 24 * 60)), now, Math.Clamp(settings.Limit, 100, 5000), ct);
        var events = lines.Select(line => DbAccessRiskEvent.TryParse(line.Line, line.Timestamp)).OfType<DbAccessRiskEvent>().ToList();
        if (events.Count == 0)
            return;
        await using var scope = scopes.CreateAsyncScope();
        await ProcessAsync(scope.ServiceProvider, events, settings, now, ct);
    }

    /// <summary>Scores and acts on one window of events (tests call this without Loki).</summary>
    public static async Task<IReadOnlyList<Outcome>> ProcessAsync(
        IServiceProvider services, IReadOnlyList<DbAccessRiskEvent> events, DbAccessRiskOptions settings,
        DateTimeOffset now, CancellationToken ct)
    {
        var db = services.GetRequiredService<IdentityDbContext>();
        var riskStore = services.GetService<ISessionRiskStore>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<DbAccessRiskWorker>();
        var outcomes = new List<Outcome>();
        var windowStart = now.AddMinutes(-settings.WindowMinutes).UtcDateTime;
        foreach (var risk in DbAccessRiskScorer.Score(events.Where(item => item.Time >= windowStart), settings))
        {
            if (risk.Action == DbAccessRiskAction.None || !Guid.TryParse(risk.UserId, out var userId))
                continue;
            var enforce = settings.Mode == DbAccessRiskMode.Enforce;
            var decision = (risk.Action, enforce) switch
            {
                (DbAccessRiskAction.Revoke, true) => "revoked",
                (DbAccessRiskAction.Revoke, false) => "would_revoke",
                (_, true) => "step_up_required",
                _ => "would_step_up",
            };
            var marker = $"\"decision\":\"{decision}\"";
            // Once per person, decision and window, across replicas.
            if (await db.SecurityEvents.AsNoTracking().AnyAsync(item => item.EventType == EventType && item.UserId == userId &&
                    item.Timestamp >= windowStart && item.Details != null && item.Details.Contains(marker), ct))
                continue;

            var revoked = 0;
            if (enforce)
            {
                if (riskStore is not null)
                {
                    try
                    {
                        await riskStore.DemandStepUpAsync(userId, now.ToUnixTimeSeconds(), TimeSpan.FromHours(12), ct);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogWarning("DB access risk step-up demand failed: {Reason}", exception.GetType().Name);
                    }
                }
                if (risk.Action == DbAccessRiskAction.Revoke)
                {
                    var reason = $"Automated: database access risk score {risk.Score} " +
                                 $"({string.Join(", ", risk.Reasons.Select(item => item.Risk))}).";
                    revoked = (await DbAccessAutomatedRevocation.RevokeAsync(db, userId, null, reason, Actor,
                        $"db-access-risk-{now.ToUnixTimeSeconds()}", now.UtcDateTime, ct)).Count;
                }
            }

            db.SecurityEvents.Add(new SecurityEvent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                UserName = risk.Email,
                EventType = EventType,
                Severity = risk.Action == DbAccessRiskAction.Revoke ? "critical" : "warning",
                Timestamp = now.UtcDateTime,
                Details = JsonSerializer.Serialize(new
                {
                    // Same shape as the sign-in risk events so the Risk page lists it (score, band, reasons, outcome).
                    risk = new
                    {
                        score = risk.Score,
                        band = risk.Action == DbAccessRiskAction.Revoke ? "high" : "medium",
                        reasons = risk.Reasons.Select(item => new { code = "db_access_" + item.Risk, points = item.Points }),
                    },
                    outcome = decision,
                    decision,
                    mode = settings.Mode.ToString(),
                    grants = risk.GrantIds,
                    revokedGrants = revoked,
                    windowMinutes = settings.WindowMinutes,
                }),
            });
            await db.SaveChangesAsync(ct);
            logger.LogWarning(
                "db_access_risk {Decision} user {UserId} score {Score} reasons {Reasons} revoked {Revoked}",
                decision, userId, risk.Score, string.Join(",", risk.Reasons.Select(item => item.Risk)), revoked);
            outcomes.Add(new Outcome(risk, decision, revoked));
        }
        return outcomes;
    }
}
