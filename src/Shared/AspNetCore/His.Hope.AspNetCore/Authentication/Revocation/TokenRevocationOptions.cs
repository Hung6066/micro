namespace His.Hope.AspNetCore.Authentication.Revocation;

/// <summary>What the revocation check does when the revocation store cannot be read.</summary>
public enum TokenRevocationFailMode
{
    /// <summary>Allow the request (log a rate-limited warning and count the failure).</summary>
    Open,

    /// <summary>Reject the token as if it were revoked.</summary>
    Closed
}

/// <summary>Configuration section <c>Authentication:Revocation</c>.</summary>
public sealed class TokenRevocationOptions
{
    public const string SectionName = "Authentication:Revocation";

    /// <summary>Opt-in per service. When false the check is not performed at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Seconds a decision for one token (allowed, revoked or store failure) is reused in-process.
    /// 0 disables the cache. Values above 10 are capped to 10 so a revocation applies within seconds.
    /// </summary>
    public int CacheSeconds { get; set; } = 5;

    public TokenRevocationFailMode FailMode { get; set; } = TokenRevocationFailMode.Open;

    /// <summary>
    /// <c>Redis:KeyPrefix</c> of IdentityService, i.e. the namespace its revocation keys live under.
    /// Null means "the same prefix as this service" (shared project Redis user, or IdentityService itself).
    /// </summary>
    public string? IdentityRedisKeyPrefix { get; set; }

    /// <summary>Upper bound on cached decisions (one per token).</summary>
    public int CacheSizeLimit { get; set; } = 100_000;

    /// <summary>Minimum seconds between two "revocation check failed" warnings.</summary>
    public int FailureLogIntervalSeconds { get; set; } = 60;

    internal TimeSpan EffectiveCacheDuration =>
        TimeSpan.FromSeconds(Math.Clamp(CacheSeconds, 0, 10));
}
