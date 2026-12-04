using System.Net;
using System.Security.Claims;
using His.Hope.CommerceService.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Mvc;
using StackExchange.Redis;
using His.Hope.SharedKernel.Protocol;

namespace His.Hope.CommerceService.Api.Middleware;

/// <summary>
/// Rate limits and audits commerce traffic keyed by (client_id, tenant_id).
/// Emits security alerts for cross-tenant writes attempted without JIT elevation.
/// </summary>
public sealed class CommerceSecurityMiddleware
{
    private const string ElevationHeader = HisHopeProtocolConstants.Headers.SupportElevationId;
    private readonly RequestDelegate _next;
    private readonly ILogger<CommerceSecurityMiddleware> _logger;
    private readonly IConnectionMultiplexer? _redis;
    private readonly int _maxRequestsPerClientTenant;
    private readonly TimeSpan _window;
    /// <summary>Per-pod fallback window used while Redis is unreachable, so the limit never simply switches off.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long WindowStart, int Count)> _localWindows = new();

    public CommerceSecurityMiddleware(
        RequestDelegate next,
        ILogger<CommerceSecurityMiddleware> logger,
        IConfiguration configuration,
        IConnectionMultiplexer? redis = null)
    {
        _next = next;
        _logger = logger;
        _redis = redis;
        _maxRequestsPerClientTenant = configuration.GetValue("Commerce:RateLimit:MaxRequestsPerClientTenant", 120);
        _window = TimeSpan.FromMinutes(configuration.GetValue("Commerce:RateLimit:WindowMinutes", 1));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1/commerce", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            await _next(context);
            return;
        }

        var clientId = ResolveClientId(context.User);
        var tenantId = context.User.GetTokenTenant() ?? "unknown";
        // Per signed-in user: every buyer of a tenant comes through the same client_id, so a
        // client+tenant bucket would make all buyers share one budget.
        var rateLimitKey = $"ratelimit:commerce:{clientId}:{tenantId}:{context.User.GetUserId() ?? "anonymous"}";

        if (!await IncrementAndCheckLimit(context, rateLimitKey, _maxRequestsPerClientTenant))
            return;

        var resolvedTenant = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: IsMutation(context.Request.Method));
        if (resolvedTenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (IsMutation(context.Request.Method) &&
            CommerceHttpExtensions.IsCrossTenant(context.User, resolvedTenant))
        {
            if (!TryGetElevationId(context, out var elevationId))
            {
                His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.RecordSecurityDenial("support_elevation_required");
                LogCrossTenantWriteAlert(context, clientId, tenantId, resolvedTenant);
                await WriteElevationProblemAsync(
                    context,
                    "support_elevation_required",
                    "Support elevation is required.",
                    "Cross-tenant commerce writes require an approved support elevation.");
                return;
            }

            var verifier = context.RequestServices.GetService<ICommerceSupportElevationVerifier>()
                ?? new DenyUnverifiableSupportElevationVerifier();
            if (!await verifier.IsApprovedAsync(context, elevationId, tenantId, resolvedTenant, context.RequestAborted))
            {
                _logger.LogWarning(
                    "SECURITY_ALERT commerce_cross_tenant_write_unverified_elevation method={Method} path={Path} clientId={ClientId} sourceTenant={SourceTenant} targetTenant={TargetTenant} userId={UserId} elevationId={ElevationId}",
                    context.Request.Method,
                    context.Request.Path.Value,
                    clientId,
                    tenantId,
                    resolvedTenant,
                    context.User.GetUserId(),
                    elevationId);
                His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.RecordSecurityDenial("support_elevation_invalid");
                await WriteElevationProblemAsync(
                    context,
                    "support_elevation_invalid",
                    "Support elevation could not be verified.",
                    "The support elevation is unknown, expired, not approved, or not for this tenant.");
                return;
            }
        }

        var started = DateTimeOffset.UtcNow;
        // Every commerce change made while serving this request is audited under this user.
        using (His.Hope.CommerceService.Infrastructure.Persistence.CommerceAuditContext.Begin(
                   context.User.GetUserId() ?? clientId,
                   context.Request.Headers[HisHopeProtocolConstants.Headers.CorrelationId].FirstOrDefault() ?? context.TraceIdentifier))
        {
            await _next(context);
        }

        _logger.LogInformation(
            "Commerce audit {Method} {Path} status={StatusCode} clientId={ClientId} tenantId={TenantId} resolvedTenant={ResolvedTenant} userId={UserId} durationMs={DurationMs}",
            context.Request.Method,
            context.Request.Path.Value,
            context.Response.StatusCode,
            clientId,
            tenantId,
            resolvedTenant,
            context.User.GetUserId(),
            (DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }

    private void LogCrossTenantWriteAlert(
        HttpContext context,
        string clientId,
        string sourceTenant,
        string targetTenant)
    {
        _logger.LogWarning(
            "SECURITY_ALERT commerce_cross_tenant_write_without_jit method={Method} path={Path} clientId={ClientId} sourceTenant={SourceTenant} targetTenant={TargetTenant} userId={UserId}",
            context.Request.Method,
            context.Request.Path.Value,
            clientId,
            sourceTenant,
            targetTenant,
            context.User.GetUserId());
    }

    private static bool TryGetElevationId(HttpContext context, out Guid elevationId)
    {
        elevationId = Guid.Empty;
        return context.Request.Headers.TryGetValue(ElevationHeader, out var values) &&
               Guid.TryParse(values.FirstOrDefault(), out elevationId) &&
               elevationId != Guid.Empty;
    }

    private static async Task WriteElevationProblemAsync(HttpContext context, string errorCode, string title, string detail)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/problem+json";
        var problem = new ProblemDetails
        {
            Type = $"https://his-hope.com/errors/{errorCode}",
            Title = title,
            Status = StatusCodes.Status403Forbidden,
            Detail = detail,
            Instance = context.Request.Path
        };
        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["correlationId"] = context.TraceIdentifier;
        problem.Extensions["traceId"] = context.TraceIdentifier;
        await context.Response.WriteAsJsonAsync(problem);
    }

    private static bool IsMutation(string method) =>
        HttpMethods.IsPost(method) ||
        HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) ||
        HttpMethods.IsDelete(method);

    private static string ResolveClientId(ClaimsPrincipal user) =>
        user.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.ClientId)?.Value ??
        user.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value ??
        "anonymous";

    private long IncrementLocalWindow(string key)
    {
        var windowTicks = _window.Ticks;
        var now = DateTime.UtcNow.Ticks;
        var entry = _localWindows.AddOrUpdate(
            key,
            _ => (now, 1),
            (_, current) => now - current.WindowStart >= windowTicks ? (now, 1) : (current.WindowStart, current.Count + 1));
        if (_localWindows.Count > 10_000)
        {
            foreach (var stale in _localWindows.Where(item => now - item.Value.WindowStart >= windowTicks).Select(item => item.Key).ToArray())
                _localWindows.TryRemove(stale, out _);
        }
        return entry.Count;
    }

    private async Task<bool> IncrementAndCheckLimit(HttpContext context, string key, int limit)
    {
        long currentCount = 0;

        // Checked per request: a multiplexer that was down at startup reconnects on its own.
        if (_redis?.IsConnected == true)
        {
            try
            {
                var db = _redis!.GetDatabase();
                var now = DateTime.UtcNow;
                var minScore = now.AddSeconds(-_window.TotalSeconds).Ticks;
                await db.SortedSetRemoveRangeByScoreAsync(key, 0, minScore);
                await db.SortedSetAddAsync(key, Guid.NewGuid().ToString(), now.Ticks);
                currentCount = await db.SortedSetLengthAsync(key);
                await db.KeyExpireAsync(key, _window * 2);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Commerce rate limit Redis failure for {Key}; using the local window", key);
                currentCount = IncrementLocalWindow(key);
            }
        }
        else
        {
            currentCount = IncrementLocalWindow(key);
        }

        context.Response.Headers["X-RateLimit-Limit"] = limit.ToString();
        context.Response.Headers["X-RateLimit-Remaining"] = Math.Max(0, limit - currentCount).ToString();

        if (currentCount > limit)
        {
            context.Response.StatusCode = (int)HttpStatusCode.TooManyRequests;
            context.Response.Headers["Retry-After"] = _window.TotalSeconds.ToString();
            return false;
        }

        return true;
    }
}

public static class CommerceSecurityMiddlewareExtensions
{
    public static IApplicationBuilder UseCommerceSecurity(this IApplicationBuilder app) =>
        app.UseMiddleware<CommerceSecurityMiddleware>();
}
