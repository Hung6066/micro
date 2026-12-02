using System.Security.Claims;
using His.Hope.Contracts;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Audit;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Self-service second factors for the signed-in user (the /Account/Security page and any
/// authenticated client), next to the existing MFA, passkey and session endpoints: list and
/// remove passkeys, regenerate recovery codes and turn the authenticator app off. Every change
/// needs a fresh MFA step-up (a passkey for a privileged account under the enforced passkey
/// policy), the page CSRF token when it comes from the sign-in cookie, and is audited. A
/// privileged account (super admin, openship-ops-* member) is never left without a second
/// factor, and never loses its last passkey while the passkey policy is enforced.
/// </summary>
public static class AccountSecurityEndpoints
{
    public const string PasskeysRoute = "/api/v1/auth/passkeys";
    public const string RecoveryCodesSegment = "/mfa/recovery-codes";
    public const string DisableTotpSegment = "/mfa/disable";
    public const int RecoveryCodeCount = 8;

    public const string LastPrivilegedPasskeyErrorCode = "last_privileged_passkey";
    public const string PrivilegedSecondFactorErrorCode = "privileged_second_factor_required";

    public static RouteGroupBuilder MapAccountSecurityEndpoints(this RouteGroupBuilder auth)
    {
        var passkeys = auth.MapGroup("/passkeys").RequireAuthorization();

        passkeys.MapGet(string.Empty, async (
            HttpContext httpContext,
            IdentityDbContext db,
            IConfiguration configuration,
            CancellationToken ct) =>
        {
            if (GetUserId(httpContext) is not { } userId) return Results.Unauthorized();
            var key = userId.ToString();
            var items = await db.PasskeyCredentials.AsNoTracking()
                .Where(item => item.UserId == key)
                .OrderBy(item => item.CreatedAt)
                .Select(item => new { item.Id, item.CredentialId, item.CreatedAt, item.LastUsedAt })
                .ToListAsync(ct);
            var policy = new PrivilegedPasskeyPolicy(db, configuration);
            return Results.Ok(new
            {
                passkeys = items.Select(item => new
                {
                    id = item.Id,
                    // Enough to tell two keys apart; the credential id itself is not a secret.
                    label = item.CredentialId.Length > 6 ? item.CredentialId[^6..] : item.CredentialId,
                    createdAt = DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc),
                    lastUsedAt = DateTime.SpecifyKind(item.LastUsedAt, DateTimeKind.Utc)
                }),
                privileged = await policy.IsPrivilegedAsync(userId, ct),
                passkeyPolicy = policy.Mode.ToString().ToLowerInvariant()
            });
        })
        .WithOpenApi();

        passkeys.MapDelete("/{id:guid}", async (
            Guid id,
            HttpContext httpContext,
            IdentityDbContext db,
            IConfiguration configuration,
            IConnectionMultiplexer redis,
            IAuditService audit,
            CancellationToken ct) =>
        {
            if (GetUserId(httpContext) is not { } userId) return Results.Unauthorized();
            if (StepUpAuthenticationGuard.RequireFreshMfa(httpContext) is { } stepUp) return stepUp;

            var key = userId.ToString();
            var credential = await db.PasskeyCredentials.SingleOrDefaultAsync(item => item.Id == id && item.UserId == key, ct);
            if (credential is null) return Results.NotFound();

            var remaining = await db.PasskeyCredentials.CountAsync(item => item.UserId == key && item.Id != id, ct);
            var hasTotp = await db.UserMfas.AsNoTracking().AnyAsync(item => item.UserId == userId && item.IsEnabled, ct);
            var policy = new PrivilegedPasskeyPolicy(db, configuration);
            if (remaining == 0 && await policy.IsPrivilegedAsync(userId, ct))
            {
                if (policy.Mode == PrivilegedPasskeyMode.Enforce)
                    return Conflict(LastPrivilegedPasskeyErrorCode,
                        "A privileged account must keep at least one passkey while the passkey policy is enforced. Register another passkey first.");
                if (!hasTotp)
                    return Conflict(PrivilegedSecondFactorErrorCode,
                        "A privileged account must keep a second factor. Turn on the authenticator app or register another passkey first.");
            }

            db.PasskeyCredentials.Remove(credential);
            // Without any factor left the sign-in must not wait for a second step it cannot finish.
            if (remaining == 0 && !hasTotp &&
                await db.Users.SingleOrDefaultAsync(item => item.Id == userId, ct) is { TwoFactorEnabled: true } user)
                user.TwoFactorEnabled = false;
            await db.SaveChangesAsync(ct);

            var pointerKey = $"hishop:passkey:credential-pointer:{key}";
            var redisDb = redis.GetDatabase();
            if (await redisDb.StringGetAsync(pointerKey) == credential.CredentialId)
            {
                var next = await db.PasskeyCredentials.AsNoTracking().Where(item => item.UserId == key)
                    .OrderByDescending(item => item.CreatedAt).Select(item => item.CredentialId).FirstOrDefaultAsync(ct);
                if (next is null)
                    await redisDb.KeyDeleteAsync(pointerKey, CommandFlags.DemandMaster);
                else
                    await redisDb.StringSetAsync(pointerKey, next, flags: CommandFlags.DemandMaster);
            }

            await AdminAudit.LogAsync(audit, httpContext, "PASSKEY_REMOVE", nameof(PasskeyCredential), id.ToString("D"), ct);
            return Results.NoContent();
        })
        .RequireCookieCsrf()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        auth.MapPost(RecoveryCodesSegment, async (
            HttpContext httpContext,
            IdentityDbContext db,
            RecoveryCodeService recoveryCodeService,
            IAuditService audit,
            CancellationToken ct) =>
        {
            if (GetUserId(httpContext) is not { } userId) return Results.Unauthorized();
            if (StepUpAuthenticationGuard.RequireFreshMfa(httpContext) is { } stepUp) return stepUp;

            var mfa = await db.UserMfas.SingleOrDefaultAsync(item => item.UserId == userId, ct);
            if (mfa is not { IsEnabled: true })
                return Results.Problem("The authenticator app is not turned on.", statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            var codes = recoveryCodeService.GenerateCodes(RecoveryCodeCount);
            mfa.RecoveryCodes = codes.Select(recoveryCodeService.HashCode).ToArray();
            mfa.BackupCodesUsed = 0;
            mfa.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await AdminAudit.LogAsync(audit, httpContext, "MFA_RECOVERY_CODES_REGENERATE", nameof(UserMfa), userId.ToString("D"), ct);

            // Shown once: only the hashes are stored.
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { recoveryCodes = codes, recoveryCodesRemaining = codes.Length });
        })
        .RequireAuthorization()
        .RequireCookieCsrf()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        auth.MapPost(DisableTotpSegment, async (
            HttpContext httpContext,
            IdentityDbContext db,
            IConfiguration configuration,
            IAuditService audit,
            CancellationToken ct) =>
        {
            if (GetUserId(httpContext) is not { } userId) return Results.Unauthorized();
            if (StepUpAuthenticationGuard.RequireFreshMfa(httpContext) is { } stepUp) return stepUp;

            var mfa = await db.UserMfas.SingleOrDefaultAsync(item => item.UserId == userId, ct);
            if (mfa is not { IsEnabled: true })
                return Results.Problem("The authenticator app is not turned on.", statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            var key = userId.ToString();
            var passkeyCount = await db.PasskeyCredentials.CountAsync(item => item.UserId == key, ct);
            if (passkeyCount == 0 && await new PrivilegedPasskeyPolicy(db, configuration).IsPrivilegedAsync(userId, ct))
                return Conflict(PrivilegedSecondFactorErrorCode,
                    "A privileged account must keep a second factor. Register a passkey before turning the authenticator app off.");

            // The secret and the recovery codes go with the authenticator; enrolling again starts fresh.
            db.UserMfas.Remove(mfa);
            var user = await db.Users.SingleAsync(item => item.Id == userId, ct);
            // Passkeys stay a required second step at sign-in; without them MFA is off.
            user.TwoFactorEnabled = passkeyCount > 0;
            await db.SaveChangesAsync(ct);
            await AdminAudit.LogAsync(audit, httpContext, "MFA_TOTP_DISABLE", nameof(UserMfa), userId.ToString("D"), ct);
            return Results.Ok(new { enabled = false, passkeys = passkeyCount });
        })
        .RequireAuthorization()
        .RequireCookieCsrf()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        return auth;
    }

    private static IResult Conflict(string errorCode, string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = errorCode });

    private static Guid? GetUserId(HttpContext httpContext)
    {
        var value = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        return Guid.TryParse(value, out var id) ? id : null;
    }
}
