using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Jobs;

/// <summary>
/// Zero Trust 3.6: at the start of every quarter, opens one pending access review per
/// privileged account (configured super admins and openship-ops-* members) that has no
/// review created in the current quarter. The reviewer is the fixed value
/// <see cref="Reviewer"/>, so any admin except the subject can decide it. An undecided
/// quarterly review is never enforced automatically: <see cref="AccessReviewExpiryWorker"/>
/// marks it overdue and raises a security signal instead of removing access.
/// Inactive unless <c>AccessReviews:Quarterly:Enabled</c> is true.
/// </summary>
public sealed class AccessReviewQuarterlyCampaignWorker : BackgroundService
{
    public const string Reviewer = "quarterly-review";
    public const string EnabledKey = "AccessReviews:Quarterly:Enabled";
    public const string DueDaysKey = "AccessReviews:Quarterly:DueDays";
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan SweepLockTtl = TimeSpan.FromMinutes(10);
    private const string SweepLockKey = "identity:access-review-quarterly:sweep";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IdentityRedisLock _distributedLock;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;
    private readonly ILogger<AccessReviewQuarterlyCampaignWorker> _logger;

    public AccessReviewQuarterlyCampaignWorker(
        IServiceScopeFactory scopeFactory,
        IdentityRedisLock distributedLock,
        IConfiguration configuration,
        TimeProvider clock,
        ILogger<AccessReviewQuarterlyCampaignWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _distributedLock = distributedLock;
        _configuration = configuration;
        _clock = clock;
        _logger = logger;
    }

    public bool Enabled => _configuration.GetValue(EnabledKey, false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Quarterly access review campaign worker started (enabled: {Enabled})", Enabled);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (Enabled)
                    await OpenQuarterlyReviewsAsync(stoppingToken);
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Quarterly access review campaign failed");
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }

    /// <summary>Creates the missing reviews of the current quarter; returns how many were created.</summary>
    public async Task<int> OpenQuarterlyReviewsAsync(CancellationToken ct)
    {
        await using var sweepLease = await _distributedLock.TryAcquireAsync(SweepLockKey, SweepLockTtl);
        if (sweepLease is null)
        {
            _logger.LogDebug("Quarterly access review campaign is already running on another replica");
            return 0;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = _clock.GetUtcNow().UtcDateTime;
        var quarterStart = QuarterStart(now);
        var dueDays = Math.Clamp(_configuration.GetValue(DueDaysKey, 30), 1, 90);

        var privileged = await new PrivilegedPasskeyPolicy(db, _configuration).ListAsync(ct);
        if (privileged.Count == 0)
            return 0;
        var ids = privileged.Select(account => account.UserId).ToArray();
        var alreadyReviewed = (await db.AccessReviews.AsNoTracking()
                .Where(review => ids.Contains(review.SubjectUserId) && review.CreatedAt >= quarterStart)
                .Select(review => review.SubjectUserId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var created = 0;
        foreach (var account in privileged.Where(account => !alreadyReviewed.Contains(account.UserId)))
        {
            db.AccessReviews.Add(new AccessReview
            {
                Id = Guid.NewGuid(),
                SubjectUserId = account.UserId,
                Reviewer = Reviewer,
                // Privilege comes from super-admin configuration and openship-ops-* groups, not from
                // roles, so no role is listed: a "revoke" decision records the decision and ends the
                // subject's sessions; removing the group membership is a separate, explicit step.
                RoleIdsJson = "[]",
                Status = "pending",
                CreatedAt = now,
                DueAt = now.AddDays(dueDays)
            });
            created++;
        }

        if (created > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Opened {Count} quarterly access reviews for {Quarter}", created, QuarterLabel(quarterStart));
        }
        return created;
    }

    public static DateTime QuarterStart(DateTime now) =>
        new(now.Year, (now.Month - 1) / 3 * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string QuarterLabel(DateTime quarterStart) =>
        $"{quarterStart:yyyy}-Q{(quarterStart.Month - 1) / 3 + 1}";
}
