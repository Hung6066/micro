using System.Globalization;
using His.Hope.IdentityService.Application.Risk;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Infrastructure.Services;

/// <summary>
/// Redis-backed session risk (Zero Trust 3.5 R1): one small record per sign-in, keyed by user
/// and <c>auth_time</c>, and one pending step-up demand per user. Both expire on their own.
/// </summary>
public sealed class RedisSessionRiskStore(IConnectionMultiplexer redis) : ISessionRiskStore
{
    public Task SaveAsync(Guid userId, long authTime, SessionRisk risk, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
        redis.GetDatabase().StringSetAsync(SessionRiskKeys.Session(userId, authTime), risk.ToJson(), lifetime);

    public async Task<SessionRisk?> GetAsync(Guid userId, long authTime, CancellationToken cancellationToken = default)
    {
        var value = await redis.GetDatabase().StringGetAsync(SessionRiskKeys.Session(userId, authTime));
        return value.HasValue ? SessionRisk.Parse(value.ToString()) : null;
    }

    public Task DemandStepUpAsync(Guid userId, long demandedAt, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
        redis.GetDatabase().StringSetAsync(
            SessionRiskKeys.StepUpDemand(userId),
            demandedAt.ToString(CultureInfo.InvariantCulture),
            lifetime,
            When.NotExists);

    public async Task<long?> GetStepUpDemandAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var value = await redis.GetDatabase().StringGetAsync(SessionRiskKeys.StepUpDemand(userId));
        return value.HasValue && long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var demandedAt)
            ? demandedAt
            : null;
    }
}
