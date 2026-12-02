using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Application.DTOs;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Audit;
using His.Hope.Contracts.Identity;
using His.Hope.Contracts;
using His.Hope.SharedKernel.Authorization;
using His.Hope.SharedKernel.Domain.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

public static class MfaEndpoints
{
    public static RouteGroupBuilder MapMfaEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet(IdentityApiRoutes.MfaMethodsSegment, async (
            HttpContext httpContext,
            OidcLoginCompletionService completion,
            CancellationToken ct) =>
        {
            var methods = await completion.GetPendingMfaMethodsAsync(httpContext, ct);
            return methods is null
                ? Results.Unauthorized()
                : Results.Ok(new
                {
                    preferredMethod = methods.PreferredMethod,
                    availableMethods = methods.AvailableMethods,
                    isUnfamiliarDevice = methods.IsUnfamiliarDevice,
                    redirectHandle = methods.RedirectHandle
                });
        })
        .AllowAnonymous()
        .WithOpenApi();

        group.MapGet("/mfa/status", async (
            HttpContext httpContext,
            IdentityDbContext db,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var mfa = await db.UserMfas
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.UserId == userId.Value, ct);

            var browserAuthentication = await httpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            var completedMfa = HasCompletedMfa(httpContext.User) ||
                (browserAuthentication.Succeeded && browserAuthentication.Principal is not null &&
                 HasCompletedMfa(browserAuthentication.Principal));

            return Results.Ok(new
            {
                enabled = mfa?.IsEnabled == true,
                requiresMfa = mfa?.IsEnabled == true && !completedMfa,
                enrolledAt = mfa?.EnrolledAt,
                recoveryCodesRemaining = mfa?.RecoveryCodes.Length ?? 0
            });
        })
        .RequireAuthorization()
        .WithOpenApi();

        group.MapPost(IdentityApiRoutes.MfaEnrollSegment, async (
            HttpContext httpContext,
            TotpService totpService,
            RecoveryCodeService recoveryCodeService,
            IMfaSecretEncryptor encryptor,
            IdentityDbContext db,
            UserManager<User> userManager,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var user = Guard.Against.NotFound(
                await userManager.FindByIdAsync(userId.Value.ToString()), "User", userId.Value);

            var existing = await db.UserMfas
                .FirstOrDefaultAsync(m => m.UserId == userId.Value, ct);

            if (existing is { IsEnabled: true })
                return Results.Problem("MFA is already enabled.", statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            // SECURITY: as for passkey registration, adding an authenticator to an account that
            // already has a second factor (a passkey) needs a fresh MFA step-up, so a briefly
            // hijacked session cannot plant a permanent one. A first factor stays possible.
            var userKey = userId.Value.ToString();
            if (!His.Hope.IdentityService.Api.Authorization.StepUpAuthenticationGuard.HasFreshMfa(httpContext.User) &&
                await db.PasskeyCredentials.AsNoTracking().AnyAsync(item => item.UserId == userKey, ct))
                return Results.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Step-up authentication required",
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "step_up_required" });

            var secret = totpService.GenerateSecret();
            var encryptedSecret = encryptor.Encrypt(secret);
            var qrUri = totpService.GenerateQrCodeUri(secret, user.Email!);
            var rawCodes = recoveryCodeService.GenerateCodes(8);
            var hashedCodes = rawCodes.Select(recoveryCodeService.HashCode).ToArray();

            if (existing is null)
            {
                db.UserMfas.Add(new UserMfa
                {
                    UserId = userId.Value,
                    SecretKey = encryptedSecret,
                    RecoveryCodes = hashedCodes,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
            }
            else
            {
                existing.SecretKey = encryptedSecret;
                existing.RecoveryCodes = hashedCodes;
                existing.BackupCodesUsed = 0;
                existing.UpdatedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);

            return Results.Ok(new MfaEnrollResponse(secret, qrUri, rawCodes));
        })
        .RequireAuthorization()
        .WithOpenApi();

        group.MapPost(IdentityApiRoutes.MfaVerifySegment, async (
            MfaVerifyRequest request,
            HttpContext httpContext,
            OidcLoginCompletionService completion,
            IServiceProvider services,
            IConfiguration configuration,
            CancellationToken ct) =>
        {
            var pending = completion.TryGetPendingMfaContext(httpContext);
            var hasTotpCode = !string.IsNullOrWhiteSpace(request.Code);
            var hasRecoveryCode = !string.IsNullOrWhiteSpace(request.RecoveryCode);
            if (hasTotpCode == hasRecoveryCode)
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            if (pending is not null)
            {
                var result = hasRecoveryCode
                    ? await completion.CompletePendingRecoveryCodeAsync(httpContext, request.RecoveryCode!, ct)
                    : await completion.CompletePendingTotpAsync(httpContext, request.Code!, ct);
                return result.Status switch
                {
                    PendingMfaCompletionStatus.Success => Results.Ok(new
                    {
                        status = "ok",
                        userId = pending.UserId,
                        requiresMfa = false,
                        redirectUrl = result.RedirectUrl
                    }),
                    PendingMfaCompletionStatus.InvalidCode => Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidTotpCode }),
                    PendingMfaCompletionStatus.InvalidRecoveryCode => Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidRecoveryCode }),
                    PendingMfaCompletionStatus.PasskeyRequired => Results.Problem(
                        detail: "This privileged account must finish sign-in with its passkey (or a recovery code). Authenticator codes are not accepted for it.",
                        statusCode: 403,
                        extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "passkey_required" }),
                    _ => Results.Unauthorized()
                };
            }

            if (httpContext.Request.Cookies.ContainsKey("hishop_oidc_mfa"))
                return Results.Unauthorized();

            if (hasRecoveryCode)
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidRecoveryCode });

            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var userManager = services.GetRequiredService<UserManager<User>>();
            var user = Guard.Against.NotFound(
                await userManager.FindByIdAsync(userId.Value.ToString()), "User", userId.Value);

            var db = services.GetRequiredService<IdentityDbContext>();
            var mfa = await db.UserMfas
                .FirstOrDefaultAsync(m => m.UserId == userId.Value, ct);

            if (mfa is null)
                return Results.Problem("MFA is not enrolled.", statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            // Reject malformed input before decrypting the secret or invoking
            // the TOTP parser; blank codes must be a client error, never a 500.
            if (string.IsNullOrWhiteSpace(request.Code))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidTotpCode });

            var encryptor = services.GetRequiredService<IMfaSecretEncryptor>();
            var totpService = services.GetRequiredService<TotpService>();
            var decryptedSecret = encryptor.Decrypt(mfa.SecretKey);
            if (!totpService.VerifyCode(decryptedSecret, request.Code))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidTotpCode });

            mfa.IsEnabled = true;
            mfa.EnrolledAt = DateTime.UtcNow;
            mfa.UpdatedAt = DateTime.UtcNow;
            user.TwoFactorEnabled = true;
            await db.SaveChangesAsync(ct);

            // Tokens issued before MFA enrollment must not keep an MFA-free
            // session alive in Angular/mobile. The fresh token below is issued
            // after this timestamp and carries amr=pwd,otp.
            var tokenBlacklist = services.GetRequiredService<ITokenBlacklistService>();
            await tokenBlacklist.RevokeAllUserTokensAsync(user.Id.ToString(), ct);

            var roles = await userManager.GetRolesAsync(user);
            var permissions = await GetPermissionsForRoles(roles, db, user.Id, services.GetRequiredService<IConfiguration>(), ct);
            var tokenGenerator = services.GetRequiredService<JwtTokenGenerator>();
            // Zero Trust 2.2: privileged accounts are marked so step-up can demand a passkey.
            var privilegedClaims = await new His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyPolicy(db, configuration)
                    .IsPrivilegedAsync(user.Id, ct)
                ? new[] { new System.Security.Claims.Claim(His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.PrivilegedAccount, "true") }
                : Array.Empty<System.Security.Claims.Claim>();
            // The session belongs to the caller's known device (the one that just proved the
            // authenticator), which becomes trusted; without a device claim this browser is
            // recorded. Device sign-out then ends this session and its token.
            var knownDevice = His.Hope.IdentityService.Api.KnownDevices.KnownDeviceSessions.ReadDeviceClaim(httpContext.User) is { } callerDeviceId
                ? await His.Hope.IdentityService.Api.KnownDevices.KnownDeviceRegistry.TrustExistingAsync(httpContext, user.Id, callerDeviceId, ct)
                : null;
            knownDevice ??= await His.Hope.IdentityService.Api.KnownDevices.KnownDeviceRegistry.TryRecordSignInAsync(httpContext, user, trust: true, ct);
            if (knownDevice is not null)
                privilegedClaims = [.. privilegedClaims, new System.Security.Claims.Claim(
                    His.Hope.IdentityService.Application.KnownDevices.UnfamiliarDevicePolicy.DeviceClaim, knownDevice.Id.ToString())];
            var (accessToken, expiresAt) = tokenGenerator.GenerateAccessToken(
                user, roles, permissions, amrValues: ["pwd", "otp"], additionalClaims: privilegedClaims);

            var refreshTokenValue = tokenGenerator.GenerateRefreshToken();
            var sessionIssuedAt = DateTimeOffset.UtcNow;
            var isPrivileged = services.GetRequiredService<IConfiguration>().GetSection("Identity:SuperAdmin:UserIds").Get<string[]>()
                ?.Any(id => string.Equals(id, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)) == true;

            // SECURITY: BFF mode — store tokens in HttpOnly cookie session, not response body
            var sessionId = Guid.NewGuid().ToString("N");
            var csrfToken = Guid.NewGuid().ToString("N");
            var sessionData = new SessionData
            {
                UserId = user.Id.ToString(),
                Jwt = services.GetRequiredService<SessionTokenProtector>().Protect(accessToken),
                RefreshToken = services.GetRequiredService<SessionTokenProtector>().Protect(refreshTokenValue),
                Permissions = permissions.ToArray(),
                PrincipalType = AuthorizationConstants.PrincipalTypes.Human,
                CsrfToken = csrfToken,
                UserAgentHash = ComputeSha256(httpContext.Request.Headers.UserAgent.ToString()),
                IssuedAt = sessionIssuedAt,
                ExpiresAt = expiresAt,
                IsPrivileged = isPrivileged,
                IdleExpiresAt = sessionIssuedAt.Add(isPrivileged ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(30)),
                AbsoluteExpiresAt = sessionIssuedAt.Add(isPrivileged ? TimeSpan.FromHours(4) : TimeSpan.FromHours(8)),
                KnownDeviceId = knownDevice?.Id
            };

            var redis = services.GetRequiredService<IConnectionMultiplexer>();
            var rdb = redis.GetDatabase();
            await rdb.StringSetAsync(
                $"session:{sessionId}",
                JsonSerializer.Serialize(sessionData),
                TimeSpan.FromHours(1));
            // Tracked like every other BFF session, so device and "everywhere" sign-out find it.
            await services.GetRequiredService<IUserSessionTracker>().AddSessionAsync(user.Id.ToString(), sessionId);

            httpContext.Response.Cookies.Append(HisHopeProtocolConstants.Cookies.BrowserSession, sessionId, new CookieOptions
            {
                HttpOnly = true,
                Secure = httpContext.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Domain = BffHelpers.CookieDomain(configuration),
                Path = "/",
                MaxAge = TimeSpan.FromHours(1)
            });

            httpContext.Response.Cookies.Append("hishop_csrf", csrfToken, new CookieOptions
            {
                HttpOnly = false,
                Secure = httpContext.Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Domain = BffHelpers.CookieDomain(configuration),
                Path = "/",
                MaxAge = TimeSpan.FromHours(1)
            });

            return Results.Ok(new { status = "ok", userId = user.Id, requiresMfa = false });
        })
        .AllowAnonymous()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        group.MapPost(IdentityApiRoutes.MfaRecoverSegment, async (
            MfaRecoverRequest request,
            HttpContext httpContext,
            RecoveryCodeService recoveryCodeService,
            IdentityDbContext db,
            UserManager<User> userManager,
            ITokenBlacklistService tokenBlacklist,
            IAuditService audit,
            CancellationToken ct) =>
        {
            if (!HasCompletedMfa(httpContext.User))
                return Results.Forbid();

            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var user = Guard.Against.NotFound(
                await userManager.FindByIdAsync(userId.Value.ToString()), "User", userId.Value);

            var mfa = await db.UserMfas
                .FirstOrDefaultAsync(m => m.UserId == userId.Value, ct);

            if (mfa is null)
                return Results.Problem("MFA is not enrolled.", statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidMfaState });

            var codeHash = recoveryCodeService.HashCode(request.RecoveryCode);
            var index = Array.IndexOf(mfa.RecoveryCodes, codeHash);

            if (index < 0)
                return Results.Problem("Invalid recovery code.", statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidRecoveryCode });

            var codes = mfa.RecoveryCodes.ToList();
            codes.RemoveAt(index);
            mfa.RecoveryCodes = [.. codes];
            mfa.BackupCodesUsed++;
            mfa.IsEnabled = false;
            user.TwoFactorEnabled = false;
            mfa.EnrolledAt = null;
            mfa.UpdatedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await tokenBlacklist.RevokeAllUserTokensAsync(user.Id.ToString(), ct);
            await AdminAudit.LogAsync(audit, httpContext, "MFA_RECOVERY_RESET", "UserMfa", user.Id.ToString("D"), ct);

            return Results.Ok(new { message = "MFA has been reset. Re-enroll to set up a new authenticator." });
        })
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        return group;
    }

    private static Guid? GetUserId(HttpContext httpContext)
    {
        var claim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)
                    ?? httpContext.User.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject);
        return claim is not null && Guid.TryParse(claim.Value, out var id) ? id : null;
    }

    private static bool HasCompletedMfa(ClaimsPrincipal principal) =>
        principal.Claims
            .Where(claim => claim.Type is His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod
                or ClaimTypes.AuthenticationMethod
                or "http://schemas.microsoft.com/claims/authnmethodsreferences")
            .SelectMany(claim => claim.Value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(value =>
                string.Equals(value.Trim('"'), "otp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "passkey", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "recovery_code", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "device_approval", StringComparison.OrdinalIgnoreCase));

    private static async Task<List<string>> GetPermissionsForRoles(
        IList<string> roleNames, IdentityDbContext db, Guid? userId, IConfiguration configuration, CancellationToken ct)
    {
        var roleIds = await db.Roles
            .Where(r => roleNames.Contains(r.Name!))
            .Select(r => r.Id)
            .ToListAsync(ct);

        var permissions = await db.RolePermissions
            .Where(rp => roleIds.Contains(rp.RoleId))
            .Select(rp => rp.PermissionCode)
            .Distinct()
            .ToListAsync(ct);
        if (userId is Guid subjectUserId)
            permissions.AddRange(await db.BreakGlassRequests
                .Where(request => request.SubjectUserId == subjectUserId && request.Status == "approved" && request.RevokedAt == null && request.ExpiresAt > DateTime.UtcNow)
                .Select(request => request.PermissionCode)
                .ToListAsync(ct));
        var result = permissions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var configuredIds = configuration.GetSection("Identity:SuperAdmin:UserIds").Get<string[]>() ?? [];
        return configuration.GetValue("Identity:SuperAdmin:RestrictToControlPlane", false) &&
            userId is Guid subject && configuredIds.Any(id => Guid.TryParse(id, out var configured) && configured == subject)
            ? PrivilegedIdentityPermissionBoundary.Filter(result).ToList()
            : result;
    }

    private static UserDto MapToDto(User user, IList<string> roles) => new(
        user.Id, user.UserName!, user.Email!,
        user.FirstName, user.LastName, user.MiddleName,
        user.FullName, user.LicenseNumber, user.Specialty, roles);

    private static string ComputeSha256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? ""));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
