using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Claims;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace His.Hope.AspNetCore.Authentication.Revocation;

/// <summary>Why a token was refused.</summary>
public static class TokenRevocationReasons
{
    /// <summary>The token's jti is on the token blacklist.</summary>
    public const string TokenId = "jti";

    /// <summary>All tokens of the user issued at or before a time were revoked (sign out everywhere, deactivation, "not me").</summary>
    public const string User = "user";

    /// <summary>The known device the token was issued to was signed out at or after the token's iat.</summary>
    public const string Device = "device";

    /// <summary>The store could not be read and <see cref="TokenRevocationFailMode.Closed"/> is configured.</summary>
    public const string CheckFailed = "check_failed";
}

/// <summary>Result of <see cref="TokenRevocationValidator.CheckAsync"/>.</summary>
public readonly record struct TokenRevocationDecision(bool Rejected, string? Reason)
{
    public static readonly TokenRevocationDecision Allowed = new(false, null);
    public static TokenRevocationDecision Reject(string reason) => new(true, reason);
}

/// <summary>Failure put on the JWT authentication result when the token is refused by the revocation check.</summary>
public sealed class TokenRevokedException(string reason)
    : Exception($"The access token was refused by the revocation check ({reason}).")
{
    public string Reason { get; } = reason;

    /// <summary>Value of <c>error_description</c> in the <c>WWW-Authenticate</c> challenge.</summary>
    public string ErrorDescription => Reason == TokenRevocationReasons.CheckFailed
        ? "revocation_check_unavailable"
        : "token_revoked";
}

/// <summary>
/// Platform-wide access-token revocation check, shared by every JWT bearer configuration
/// (<c>His.Hope.AspNetCore</c> and <c>His.Hope.Infrastructure.Security</c>). A validated token is
/// refused when its jti is blacklisted, when its subject's "revoked before" time is at or after its
/// iat, or when the known device it was issued to was signed out at or after its iat. The state is
/// read from IdentityService's Redis keys (<see cref="IdentityRevocationKeys"/>) through an
/// <see cref="ITokenRevocationStore"/> in one round trip; decisions are reused per token for
/// <see cref="TokenRevocationOptions.CacheSeconds"/>.
/// </summary>
public sealed class TokenRevocationValidator
{
    public const string MeterName = "His.Hope.Authentication.Revocation";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Rejections = Meter.CreateCounter<long>(
        "identity_revocation_rejections_total",
        description: "Access tokens refused by the shared revocation check, by reason");

    private static readonly Counter<long> Failures = Meter.CreateCounter<long>(
        "identity_revocation_check_failures_total",
        description: "Revocation checks that could not read the revocation store");

    private readonly IOptionsMonitor<TokenRevocationOptions> _options;
    private readonly IServiceProvider _services;
    private readonly ILogger<TokenRevocationValidator> _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, CachedDecision> _cache = new(StringComparer.Ordinal);
    private long _nextFailureLogTicks;
    private long _suppressedFailures;

    public TokenRevocationValidator(
        IOptionsMonitor<TokenRevocationOptions> options,
        IServiceProvider services,
        ILogger<TokenRevocationValidator> logger,
        TimeProvider? time = null)
    {
        _options = options;
        _services = services;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// <c>JwtBearerEvents.OnTokenValidated</c> step: fails the authentication result with a
    /// <see cref="TokenRevokedException"/> when the token is refused. No-op when the validator is
    /// not registered or the check is disabled.
    /// </summary>
    public static async Task ValidateTokenAsync(TokenValidatedContext context)
    {
        if (context.Principal is null ||
            context.HttpContext.RequestServices.GetService<TokenRevocationValidator>() is not { } validator)
            return;

        var decision = await validator.CheckAsync(context.Principal, context.HttpContext.RequestAborted);
        if (decision.Rejected)
            context.Fail(new TokenRevokedException(decision.Reason!));
    }

    /// <summary>
    /// <c>JwtBearerEvents.OnChallenge</c> step: a refused token is answered with
    /// <c>WWW-Authenticate: Bearer error="invalid_token", error_description="token_revoked"</c>.
    /// </summary>
    public static void ApplyChallenge(JwtBearerChallengeContext context)
    {
        if (context.AuthenticateFailure is not TokenRevokedException revoked)
            return;
        context.Error = "invalid_token";
        context.ErrorDescription = revoked.ErrorDescription;
    }

    /// <summary>Decides whether a validated principal must be refused.</summary>
    public async Task<TokenRevocationDecision> CheckAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        var options = _options.CurrentValue;
        if (!options.Enabled)
            return TokenRevocationDecision.Allowed;

        var subject = ReadSubject(principal);
        var tokenId = NullIfEmpty(principal.FindFirst("jti")?.Value);
        var deviceId = Guid.TryParse(principal.FindFirst(IdentityRevocationKeys.KnownDeviceClaim)?.Value, out var device)
            ? device
            : (Guid?)null;
        if (subject is null && tokenId is null && deviceId is null)
            return TokenRevocationDecision.Allowed;

        var issuedAt = ReadIssuedAt(principal);
        var cacheDuration = options.EffectiveCacheDuration;
        var cacheKey = string.Join('\n', subject, tokenId, deviceId?.ToString("N"),
            issuedAt?.ToString(CultureInfo.InvariantCulture));
        var now = _time.GetUtcNow();

        TokenRevocationDecision decision;
        if (cacheDuration > TimeSpan.Zero &&
            _cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > now)
        {
            decision = cached.Decision;
        }
        else
        {
            decision = await EvaluateAsync(options, new TokenRevocationQuery(subject, tokenId, deviceId), issuedAt, cancellationToken);
            if (cacheDuration > TimeSpan.Zero)
                Remember(options, cacheKey, new CachedDecision(decision, now + cacheDuration), now);
        }

        if (decision.Rejected)
        {
            Rejections.Add(1, new KeyValuePair<string, object?>("reason", decision.Reason));
            _logger.LogWarning(
                "Access token refused by the revocation check: reason={Reason}, subject={Subject}, jti={Jti}",
                decision.Reason, subject, tokenId);
        }

        return decision;
    }

    private async Task<TokenRevocationDecision> EvaluateAsync(
        TokenRevocationOptions options,
        TokenRevocationQuery query,
        long? issuedAt,
        CancellationToken cancellationToken)
    {
        TokenRevocationState state;
        try
        {
            var store = _services.GetService<ITokenRevocationStore>()
                ?? throw new InvalidOperationException(
                    "Authentication:Revocation is enabled but no ITokenRevocationStore is registered (call AddHisHopeTokenRevocationStore).");
            state = await store.ReadAsync(query, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Failures.Add(1);
            LogFailure(options, exception);
            return options.FailMode == TokenRevocationFailMode.Closed
                ? TokenRevocationDecision.Reject(TokenRevocationReasons.CheckFailed)
                : TokenRevocationDecision.Allowed;
        }

        if (state.TokenIdRevoked)
            return TokenRevocationDecision.Reject(TokenRevocationReasons.TokenId);
        if (IsIssuedAtOrBefore(issuedAt, state.UserTokensRevokedAt))
            return TokenRevocationDecision.Reject(TokenRevocationReasons.User);
        if (IsIssuedAtOrBefore(issuedAt, state.DeviceTokensRevokedAt))
            return TokenRevocationDecision.Reject(TokenRevocationReasons.Device);
        return TokenRevocationDecision.Allowed;
    }

    /// <summary>
    /// True when a token issued at <paramref name="issuedAt"/> (Unix seconds) falls under a revocation
    /// recorded at <paramref name="revokedAt"/>: iat ≤ revokedAt, compared in whole seconds because iat
    /// has second precision. A token without iat/auth_time counts as revoked once a revocation exists.
    /// </summary>
    public static bool IsIssuedAtOrBefore(long? issuedAt, DateTimeOffset? revokedAt)
    {
        if (revokedAt is not { } revoked)
            return false;
        return issuedAt is not { } iat || iat <= revoked.ToUnixTimeSeconds();
    }

    private void Remember(TokenRevocationOptions options, string key, CachedDecision value, DateTimeOffset now)
    {
        if (_cache.Count >= Math.Max(1, options.CacheSizeLimit))
        {
            foreach (var entry in _cache)
            {
                if (entry.Value.ExpiresAt <= now)
                    _cache.TryRemove(entry.Key, out _);
            }

            if (_cache.Count >= Math.Max(1, options.CacheSizeLimit))
                _cache.Clear();
        }

        _cache[key] = value;
    }

    private void LogFailure(TokenRevocationOptions options, Exception exception)
    {
        var nowTicks = _time.GetUtcNow().UtcTicks;
        var next = Interlocked.Read(ref _nextFailureLogTicks);
        if (nowTicks < next ||
            Interlocked.CompareExchange(
                ref _nextFailureLogTicks,
                nowTicks + TimeSpan.FromSeconds(Math.Max(1, options.FailureLogIntervalSeconds)).Ticks,
                next) != next)
        {
            Interlocked.Increment(ref _suppressedFailures);
            return;
        }

        var suppressed = Interlocked.Exchange(ref _suppressedFailures, 0);
        _logger.LogWarning(
            exception,
            "Token revocation check failed ({FailMode}: request {Outcome}); {Suppressed} earlier failure(s) not logged.",
            options.FailMode,
            options.FailMode == TokenRevocationFailMode.Closed ? "rejected" : "allowed",
            suppressed);
    }

    private static string? ReadSubject(ClaimsPrincipal principal)
    {
        var subject = NullIfEmpty(principal.FindFirst(HisHopeProtocolConstants.Claims.Subject)?.Value)
            ?? NullIfEmpty(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        // IdentityService records user revocations under the canonical GUID text.
        return Guid.TryParse(subject, out var userId) ? userId.ToString() : subject;
    }

    private static long? ReadIssuedAt(ClaimsPrincipal principal)
    {
        var value = principal.FindFirst("iat")?.Value ?? principal.FindFirst("auth_time")?.Value;
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private readonly record struct CachedDecision(TokenRevocationDecision Decision, DateTimeOffset ExpiresAt);
}
