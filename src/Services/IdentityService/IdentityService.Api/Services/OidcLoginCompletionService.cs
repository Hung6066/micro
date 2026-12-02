using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Api.Risk;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Security;
using His.Hope.IdentityService.Application.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using StackExchange.Redis;
using His.Hope.SharedKernel.Authorization;
using His.Hope.SharedKernel.Protocol;

namespace His.Hope.IdentityService.Api.Services;

public sealed record OidcLoginCompletionResult(bool RequiresMfa, string RedirectUrl, bool Rejected = false);
public sealed record AdaptiveMfaMethods(
    string? PreferredMethod,
    IReadOnlyList<string> AvailableMethods,
    bool IsUnfamiliarDevice,
    string RedirectHandle = "/");
public enum PendingMfaCompletionStatus
{
    Success,
    Unauthorized,
    InvalidCode,
    InvalidRecoveryCode,
    /// <summary>A privileged account with a passkey offered a one-time code while passkeys are enforced.</summary>
    PasskeyRequired
}
public sealed record PendingMfaCompletionResult(PendingMfaCompletionStatus Status, string? RedirectUrl);
public sealed record PendingMfaContext(
    string PendingId,
    Guid UserId,
    string ReturnUrl,
    bool IsUnfamiliarDevice,
    string[] AuthenticationMethods,
    DateTimeOffset CreatedAt,
    string SessionId);

public sealed record PendingMfaCookieState(string PendingId);

public sealed record PendingMfaSessionRecord(
    string PendingId,
    Guid UserId,
    string ReturnUrl,
    bool IsUnfamiliarDevice,
    string[] AuthenticationMethods,
    DateTimeOffset CreatedAt,
    string SessionId,
    string UserAgentHash)
{
    public string ToJson() => JsonSerializer.Serialize(this);

    public static PendingMfaSessionRecord FromJson(string json) =>
        JsonSerializer.Deserialize<PendingMfaSessionRecord>(json)
        ?? throw new JsonException("Pending MFA session record could not be deserialized.");
}

public static class AdaptiveMfaMethodPolicy
{
    public static AdaptiveMfaMethods Resolve(
        bool hasPasskey,
        bool hasMobileApproval,
        bool hasTotp,
        bool unfamiliarDevice)
    {
        var available = new List<string>();
        if (hasPasskey) available.Add("passkey");
        if (hasMobileApproval) available.Add("mobileApproval");
        if (hasTotp) available.Add("totp");
        var preferred = unfamiliarDevice && hasMobileApproval
            ? "mobileApproval"
            : hasPasskey ? "passkey"
            : hasMobileApproval ? "mobileApproval"
            : hasTotp ? "totp" : null;

        return new(preferred, available, unfamiliarDevice);
    }
}

/// <summary>
/// Completes every interactive authentication method through the same OIDC
/// session boundary. Primary authentication never receives an OIDC code until
/// the optional MFA step has completed.
/// </summary>
public sealed class OidcLoginCompletionService(
    SignInManager<User> signInManager,
    UserManager<User> userManager,
    IdentityDbContext db,
    IIdentityService identityService,
    IMfaSecretEncryptor encryptor,
    TotpService totpService,
    RecoveryCodeService recoveryCodeService,
    IDataProtectionProvider dataProtectionProvider,
    IConnectionMultiplexer redis,
    IConfiguration configuration)
{
    private const string CookieName = HisHopeProtocolConstants.Cookies.OidcMfa;
    private const string SessionCookieName = HisHopeProtocolConstants.Cookies.OidcMfaSession;
    private const string BrowserSessionCookieName = HisHopeProtocolConstants.Cookies.BrowserSession;
    private const string BrowserCsrfCookieName = HisHopeProtocolConstants.Cookies.BrowserCsrf;
    private static readonly TimeSpan PendingMfaLifetime = TimeSpan.FromMinutes(5);
    private readonly IDataProtector protector = dataProtectionProvider.CreateProtector("HisHope.OidcMfa.v1");
    private readonly IDatabase redisDb = redis.GetDatabase();
    private readonly MfaAttemptGuard mfaGuard = new(redis);
    private readonly His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyPolicy passkeyPolicy = new(db, configuration);
    private readonly KnownDeviceRegistry deviceRegistry = new(db, configuration);

    public async Task<OidcLoginCompletionResult> CompletePrimaryAsync(
        HttpContext context,
        User user,
        string? returnUrl,
        IReadOnlyCollection<string> authenticationMethods,
        CancellationToken cancellationToken = default)
    {
        var safeReturnUrl = ResolveSafeReturnUrl(context, returnUrl);

        // SECURITY: every primary factor (password, LDAP, SAML, external IdP,
        // passkey, mTLS) ends here, so a disabled or locked account is refused
        // centrally instead of relying on each caller to remember the check.
        if (!user.IsActive || LoginAttemptGuard.IsLockedOut(user))
        {
            await RecordRiskAsync(context, user, new(RiskEventTypes.LoginFailed, authenticationMethods, Outcome: "rejected"));
            return new(false, "/Account/Login?error=invalid_credentials", Rejected: true);
        }

        // "Không phải tôi" marked the password as compromised: a password sign-in issues no
        // session until the password is reset. Only a caller who knew the password gets here.
        if (user.PasswordChangeRequired &&
            authenticationMethods.Any(method => string.Equals(method, "pwd", StringComparison.OrdinalIgnoreCase)))
        {
            await RecordRiskAsync(context, user, new(RiskEventTypes.LoginFailed, authenticationMethods, Outcome: "password_reset_required"));
            return new(false, $"/Account/Login?error=password_reset_required&returnUrl={Uri.EscapeDataString(safeReturnUrl)}", Rejected: true);
        }

        var mfaEnabled = user.TwoFactorEnabled || await db.UserMfas
            .AsNoTracking()
            .AnyAsync(item => item.UserId == user.Id && item.IsEnabled, cancellationToken);
        if (mfaEnabled)
        {
            var sessionBinding = await GetOrCreatePendingSessionAsync(context, user);
            var pendingId = CreateOpaqueToken();
            var pending = new PendingMfaSessionRecord(
                pendingId,
                user.Id,
                safeReturnUrl,
                await IsUnfamiliarDeviceAsync(context, user, sessionBinding.IsRecognized, cancellationToken),
                authenticationMethods.ToArray(),
                DateTimeOffset.UtcNow,
                sessionBinding.SessionId,
                GetUserAgentHash(context));
            await redisDb.StringSetAsync(GetPendingMfaKey(pendingId), pending.ToJson(), PendingMfaLifetime);
            if (RiskRecorder(context) is { } riskRecorder)
                await riskRecorder.RememberPendingPrimaryAsync(pendingId, user.FailedLoginAttempts, PendingMfaLifetime);

            var protectedState = protector.Protect(JsonSerializer.Serialize(new PendingMfaCookieState(pendingId)));
            context.Response.Cookies.Append(CookieName, protectedState, new CookieOptions
            {
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Domain = BffHelpers.CookieDomain(configuration),
                Path = "/",
                MaxAge = PendingMfaLifetime
            });

            var challengePasskey = !authenticationMethods.Contains("passkey", StringComparer.OrdinalIgnoreCase) &&
                await db.PasskeyCredentials.AsNoTracking().AnyAsync(item => item.UserId == user.Id.ToString(), cancellationToken);
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordMfaChallenge(
                AdaptiveMfaMethodPolicy.Resolve(challengePasskey, challengePasskey, hasTotp: true, pending.IsUnfamiliarDevice).PreferredMethod,
                pending.IsUnfamiliarDevice);
            return new(true, $"/Account/Mfa?returnUrl={Uri.EscapeDataString(safeReturnUrl)}");
        }

        var unfamiliarDevice = RiskRecorder(context) is not null &&
            await IsUnfamiliarDeviceAsync(context, user, await HasRecognizedBrowserSessionAsync(context, user), cancellationToken);
        var authTime = await SignInAsync(context, user, authenticationMethods, mfaCompleted: false, cancellationToken);
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordSignInCompleted(authenticationMethods, null, His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.ClientTier(configuration, safeReturnUrl));
        if (RiskRecorder(context) is { } recorder)
        {
            // The entity still holds the pre-reset failure count of this password sign-in.
            await recorder.RecordAsync(SignInRiskOrigin.From(context), user, new(
                RiskEventTypes.LoginSuccess,
                authenticationMethods,
                FailedPasswordAttempts: user.FailedLoginAttempts,
                UnfamiliarDevice: unfamiliarDevice,
                AuthTime: authTime));
        }
        return new(false, safeReturnUrl);
    }

    public async Task<AdaptiveMfaMethods?> GetPendingMfaMethodsAsync(
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        var pending = TryGetPendingMfaContext(context);
        if (pending is null)
            return null;

        // A passkey used as the primary factor is not offered again as the second factor.
        var hasPasskey = !PrimaryWasPasskey(pending) && await db.PasskeyCredentials
            .AsNoTracking()
            .AnyAsync(item => item.UserId == pending.UserId.ToString(), cancellationToken);
        var hasTotp = await db.UserMfas
            .AsNoTracking()
            .AnyAsync(item => item.UserId == pending.UserId && item.IsEnabled, cancellationToken);
        // Zero Trust 2.2: CompletePendingTotpAsync refuses a one-time code from a privileged
        // account that has a passkey while passkeys are enforced, so do not offer it.
        if (hasTotp && hasPasskey &&
            passkeyPolicy.Mode == His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyMode.Enforce &&
            await passkeyPolicy.IsPrivilegedAsync(pending.UserId, cancellationToken))
            hasTotp = false;
        var methods = AdaptiveMfaMethodPolicy.Resolve(
            hasPasskey,
            hasMobileApproval: hasPasskey,
            hasTotp,
            pending.IsUnfamiliarDevice);
        if (await IsDeviceApprovalAvailableAsync(context, pending, cancellationToken))
            methods = methods with { AvailableMethods = [.. methods.AvailableMethods, UnfamiliarDevicePolicy.DeviceApprovalMethod] };

        return methods with { RedirectHandle = CreateRedirectHandle(context, pending.ReturnUrl) };
    }

    /// <summary>
    /// "Có phải bạn không?" is offered only to a sign-in from an unfamiliar device of a user
    /// who has another trusted, non-revoked device with a live session, while the method is
    /// not blocked for this pending sign-in. A privileged account under the enforced passkey
    /// policy never gets it: its sign-in must still end with a passkey.
    /// </summary>
    public async Task<bool> IsDeviceApprovalAvailableAsync(
        HttpContext context, PendingMfaContext pending, CancellationToken cancellationToken)
    {
        if (deviceRegistry.Mode == UnfamiliarDeviceMode.Off || !pending.IsUnfamiliarDevice)
            return false;
        try
        {
            if (passkeyPolicy.Mode == His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyMode.Enforce &&
                await passkeyPolicy.IsPrivilegedAsync(pending.UserId, cancellationToken))
                return false;
            if (await DeviceApprovalPrompts.IsBlockedAsync(redisDb, pending.PendingId))
                return false;

            var requestingHash = KnownDeviceRegistry.ReadTokenHash(context);
            var trusted = await db.KnownDevices.AsNoTracking()
                .Where(device => device.UserId == pending.UserId && device.TrustedAt != null && device.RevokedAt == null)
                .Select(device => new { device.Id, device.DeviceTokenHash })
                .ToListAsync(cancellationToken);
            var candidates = trusted
                .Where(device => !string.Equals(device.DeviceTokenHash, requestingHash, StringComparison.Ordinal))
                .Select(device => device.Id)
                .ToHashSet();
            if (candidates.Count == 0)
                return false;

            var live = await KnownDeviceSessions.CountLiveSessionsAsync(redisDb, new UserSessionTracker(redis), pending.UserId);
            return live.Keys.Any(candidates.Contains);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger(context)?.LogWarning(exception, "Device approval availability could not be resolved for {UserId}.", pending.UserId);
            return false;
        }
    }

    /// <summary>Finishes a pending sign-in that a trusted device approved by number matching.</summary>
    public async Task<string?> CompleteMfaWithDeviceApprovalAsync(
        HttpContext context, Guid userId, CancellationToken cancellationToken)
    {
        var pending = TryGetPendingMfaContext(context);
        if (pending is null || pending.UserId != userId)
            return null;

        // Defence in depth: the method is not offered to these accounts, and an approval
        // that was started before the policy changed cannot finish their sign-in either.
        if (passkeyPolicy.Mode == His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyMode.Enforce &&
            await passkeyPolicy.IsPrivilegedAsync(userId, cancellationToken))
        {
            Logger(context)?.LogWarning("Refused device approval as the second factor of privileged account {UserId}.", userId);
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("blocked");
            return null;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive)
            return null;

        return await CompletePendingMfaAsync(context, pending, user, UnfamiliarDevicePolicy.DeviceApprovalAmr, extraMethods: ["mfa"]);
    }

    private static ILogger<OidcLoginCompletionService>? Logger(HttpContext context) =>
        context.RequestServices?.GetService<ILogger<OidcLoginCompletionService>>();

    public async Task<string?> CompleteMfaAsync(HttpContext context, string code, CancellationToken cancellationToken)
    {
        var result = await CompletePendingTotpAsync(context, code, cancellationToken);
        return result.Status == PendingMfaCompletionStatus.Success
            ? result.RedirectUrl
            : null;
    }

    public async Task<PendingMfaCompletionResult> CompletePendingTotpAsync(
        HttpContext context,
        string code,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
            return new(PendingMfaCompletionStatus.InvalidCode, null);

        var pending = TryGetPendingMfaContext(context);
        if (pending is null)
            return new(PendingMfaCompletionStatus.Unauthorized, null);

        var user = await userManager.FindByIdAsync(pending.UserId.ToString());
        var mfa = await db.UserMfas.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == pending.UserId, cancellationToken);
        if (user is null || !user.IsActive || mfa is null || !mfa.IsEnabled)
            return new(PendingMfaCompletionStatus.Unauthorized, null);

        if (await mfaGuard.IsBlockedAsync(pending.UserId))
        {
            await DeletePendingMfaAsync(context, pending.PendingId);
            await RecordRiskAsync(context, user, new(RiskEventTypes.MfaFailed, [.. pending.AuthenticationMethods, "otp"],
                UnfamiliarDevice: pending.IsUnfamiliarDevice, Outcome: "mfa_blocked"));
            return new(PendingMfaCompletionStatus.Unauthorized, null);
        }

        // Zero Trust 2.2: a privileged account that has a passkey signs in with it.
        // The one-time code stays available only while the account has no passkey;
        // a lost passkey is recovered with a recovery code or an administrator reset.
        var passkeyMode = passkeyPolicy.Mode;
        if (passkeyMode != His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyMode.Off &&
            await passkeyPolicy.IsPrivilegedAsync(pending.UserId, cancellationToken))
        {
            var hasPasskey = await passkeyPolicy.PasskeyCountAsync(pending.UserId, cancellationToken) > 0;
            var logger = context.RequestServices.GetService<ILogger<OidcLoginCompletionService>>();
            // A sign-in that already used the passkey as its first factor has met the
            // passkey rule; its second step may be a one-time code (a passkey cannot be
            // both factors), otherwise such a sign-in could only finish with a recovery code.
            var passkeyWasPrimary = pending.AuthenticationMethods.Contains("passkey", StringComparer.OrdinalIgnoreCase);
            if (hasPasskey && !passkeyWasPrimary && passkeyMode == His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyMode.Enforce)
            {
                logger?.LogWarning("Privileged account {UserId} tried a one-time code although it has a passkey; refused.", pending.UserId);
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordSignInFailed("mfa", "passkey_required");
                return new(PendingMfaCompletionStatus.PasskeyRequired, null);
            }
            logger?.LogWarning(
                "Privileged account {UserId} is completing sign-in with a one-time code (passkey enrolled: {HasPasskey}, policy: {Mode}).",
                pending.UserId, hasPasskey, passkeyMode);
        }

        var secret = encryptor.Decrypt(mfa.SecretKey);
        if (!totpService.TryVerifyCode(secret, code.Trim(), out var totpStep) ||
            !await mfaGuard.TryConsumeTotpStepAsync(pending.UserId, totpStep))
        {
            await mfaGuard.RecordFailureAsync(pending.UserId);
            await RecordRiskAsync(context, user, new(RiskEventTypes.MfaFailed, [.. pending.AuthenticationMethods, "otp"],
                UnfamiliarDevice: pending.IsUnfamiliarDevice, Outcome: "invalid_code"));
            return new(PendingMfaCompletionStatus.InvalidCode, null);
        }
        var mfaFailures = await mfaGuard.GetFailureCountAsync(pending.UserId);
        await mfaGuard.ResetAsync(pending.UserId);

        var redirectUrl = await CompletePendingMfaAsync(context, pending, user, "otp", mfaFailures);
        return new(PendingMfaCompletionStatus.Success, redirectUrl);
    }

    public async Task<PendingMfaCompletionResult> CompletePendingRecoveryCodeAsync(
        HttpContext context,
        string recoveryCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(recoveryCode))
            return new(PendingMfaCompletionStatus.InvalidRecoveryCode, null);

        var pending = TryGetPendingMfaContext(context);
        if (pending is null)
            return new(PendingMfaCompletionStatus.Unauthorized, null);

        var user = await userManager.FindByIdAsync(pending.UserId.ToString());
        if (user is null || !user.IsActive)
            return new(PendingMfaCompletionStatus.Unauthorized, null);

        if (await mfaGuard.IsBlockedAsync(pending.UserId))
        {
            await DeletePendingMfaAsync(context, pending.PendingId);
            await RecordRiskAsync(context, user, new(RiskEventTypes.MfaFailed, [.. pending.AuthenticationMethods, "recovery_code"],
                UnfamiliarDevice: pending.IsUnfamiliarDevice, Outcome: "mfa_blocked"));
            return new(PendingMfaCompletionStatus.Unauthorized, null);
        }

        var codeHash = recoveryCodeService.HashCode(recoveryCode);
        var consumeStatus = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var mfa = await db.UserMfas
                .FromSqlInterpolated($"SELECT * FROM user_mfa WHERE user_id = {pending.UserId} FOR UPDATE")
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);
            if (mfa is null || !mfa.IsEnabled)
                return PendingMfaCompletionStatus.Unauthorized;

            var index = Array.IndexOf(mfa.RecoveryCodes, codeHash);
            if (index < 0)
                return PendingMfaCompletionStatus.InvalidRecoveryCode;

            var codes = mfa.RecoveryCodes.ToList();
            codes.RemoveAt(index);
            var updatedAt = DateTime.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE user_mfa SET recovery_codes = {codes.ToArray()}, backup_codes_used = backup_codes_used + 1, updated_at = {updatedAt} WHERE user_id = {pending.UserId} AND is_enabled = TRUE",
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return PendingMfaCompletionStatus.Success;
        });

        if (consumeStatus != PendingMfaCompletionStatus.Success)
        {
            if (consumeStatus == PendingMfaCompletionStatus.InvalidRecoveryCode)
            {
                await mfaGuard.RecordFailureAsync(pending.UserId);
                await RecordRiskAsync(context, user, new(RiskEventTypes.MfaFailed, [.. pending.AuthenticationMethods, "recovery_code"],
                    UnfamiliarDevice: pending.IsUnfamiliarDevice, Outcome: "invalid_recovery_code"));
            }
            return new(consumeStatus, null);
        }
        var mfaFailures = await mfaGuard.GetFailureCountAsync(pending.UserId);
        await mfaGuard.ResetAsync(pending.UserId);

        var redirectUrl = await CompletePendingMfaAsync(context, pending, user, "recovery_code", mfaFailures);
        return new(PendingMfaCompletionStatus.Success, redirectUrl);
    }

    public Guid? TryGetPendingMfaUserId(HttpContext context)
    {
        return TryGetPendingMfaContext(context)?.UserId;
    }

    public PendingMfaContext? TryGetPendingMfaContext(HttpContext context)
    {
        var cookieState = ReadPendingMfaCookie(context);
        if (cookieState is null)
            return null;

        var sessionId = context.Request.Cookies[BrowserSessionCookieName];
        if (string.IsNullOrWhiteSpace(sessionId))
            return null;

        return TryResolvePendingMfaContext(
            cookieState.PendingId,
            sessionId,
            expectedUserId: null,
            requiredUserAgentHash: GetUserAgentHash(context));
    }

    public bool HasLivePendingMfaContext(string pendingId, string sessionId, Guid userId)
    {
        return TryResolvePendingMfaContext(
            pendingId,
            sessionId,
            expectedUserId: userId,
            requiredUserAgentHash: null) is not null;
    }

    public async Task<string?> CompleteMfaWithPasskeyAsync(
        HttpContext context,
        Guid userId,
        CancellationToken cancellationToken,
        string secondFactorMetric = "passkey")
    {
        var pending = TryGetPendingMfaContext(context);
        if (pending is null || pending.UserId != userId)
            return null;

        // SECURITY (Zero Trust 2.2): a passkey that was the primary factor of this pending
        // login cannot also be its second factor; the second step must be a different factor
        // (one-time code or recovery code).
        if (PrimaryWasPasskey(pending))
        {
            context.RequestServices?.GetService<ILogger<OidcLoginCompletionService>>()?.LogWarning(
                "Refused a passkey as the second factor of a login whose primary factor was a passkey for {UserId}.", userId);
            return null;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive)
            return null;

        return await CompletePendingMfaAsync(context, pending, user, "passkey", secondFactorMetric: secondFactorMetric);
    }

    internal static bool PrimaryWasPasskey(PendingMfaContext pending) =>
        pending.AuthenticationMethods.Any(method =>
            string.Equals(method, "passkey", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(method, "webauthn", StringComparison.OrdinalIgnoreCase));

    private PendingMfaCookieState? ReadPendingMfaCookie(HttpContext context)
    {
        var protectedState = context.Request.Cookies[CookieName];
        if (string.IsNullOrWhiteSpace(protectedState))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PendingMfaCookieState>(protector.Unprotect(protectedState));
        }
        catch
        {
            return null;
        }
    }

    /// <returns>The auth_time claim of the new session (the key of its risk record).</returns>
    private async Task<long> SignInAsync(
        HttpContext context, User user, IReadOnlyCollection<string> authenticationMethods, bool mfaCompleted, CancellationToken cancellationToken)
    {
        var authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (permissions, tenantClaims) = await HumanSessionAuthClaims.ResolveAsync(
            userManager,
            identityService,
            user);
        var zeroTrustClaims = await ResolveZeroTrustClaimsAsync(context, user.Id, cancellationToken);
        // Every completed interactive sign-in (password, LDAP, external IdP, SAML, passkey, mTLS,
        // each after its MFA step) ends here exactly once. The tracked user is written by the
        // known-device save below; only when that save does not happen is one UPDATE issued.
        var signedInAt = DateTime.UtcNow;
        user.LastLoginAt = signedInAt;
        var deviceSignIn = await RecordKnownDeviceAsync(context, user, mfaCompleted, cancellationToken);
        await PersistLastLoginAsync(context, user, signedInAt, cancellationToken);
        if (deviceSignIn is not null)
        {
            zeroTrustClaims = [.. zeroTrustClaims, new Claim(UnfamiliarDevicePolicy.DeviceClaim, deviceSignIn.Device.Id.ToString())];
            // The browser session opened on /Account/* for this sign-in (pending MFA) belongs
            // to the same device, so prompts can be answered from it.
            await KnownDeviceSessions.BindBrowserSessionAsync(context, redisDb, user.Id, deviceSignIn.Device.Id);
        }

        var claims = authenticationMethods
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(value => new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod, value))
            .Append(new Claim(
                "auth_time",
                authTime.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.Integer64))
            .Append(new Claim(
                AuthorizationConstants.Claims.PrincipalType,
                AuthorizationConstants.PrincipalTypes.Human))
            .Concat(permissions.Select(permission => new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, permission)))
            .Concat(tenantClaims)
            .Concat(zeroTrustClaims)
            .ToArray();

        await signInManager.SignInWithClaimsAsync(user, isPersistent: false, additionalClaims: claims);
        if (deviceSignIn is { WasTrusted: false })
            await NotifyNewDeviceAsync(context, user, deviceSignIn, cancellationToken);
        return authTime;
    }

    /// <summary>
    /// Writes <see cref="User.LastLoginAt"/> when the known-device save did not already persist it
    /// (device tracking off, the registry failed, or the user entity is not tracked by this
    /// context). Bookkeeping only: a failure is logged and the sign-in continues.
    /// </summary>
    private async Task PersistLastLoginAsync(HttpContext context, User user, DateTime signedInAt, CancellationToken cancellationToken)
    {
        var entry = db.Entry(user);
        if (entry.State == EntityState.Unchanged ||
            (entry.State is EntityState.Modified or EntityState.Added && !entry.Property(item => item.LastLoginAt).IsModified))
            return;
        try
        {
            await db.Users.Where(item => item.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LastLoginAt, signedInAt), cancellationToken);
            if (entry.State == EntityState.Modified)
                entry.Property(item => item.LastLoginAt).IsModified = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger(context)?.LogWarning(exception, "Last sign-in time could not be recorded for {UserId}.", user.Id);
        }
    }

    /// <summary>
    /// Registry bookkeeping for a completed sign-in. Device tracking never decides whether the
    /// sign-in succeeds, so a failure here is logged and the sign-in continues without a device.
    /// </summary>
    private async Task<KnownDeviceSignIn?> RecordKnownDeviceAsync(
        HttpContext context, User user, bool trust, CancellationToken cancellationToken)
    {
        if (deviceRegistry.Mode == UnfamiliarDeviceMode.Off)
            return null;
        try
        {
            return await deviceRegistry.RecordSignInAsync(context, user, trust, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger(context)?.LogWarning(exception, "Known device could not be recorded for {UserId}.", user.Id);
            return null;
        }
    }

    private async Task NotifyNewDeviceAsync(
        HttpContext context, User user, KnownDeviceSignIn deviceSignIn, CancellationToken cancellationToken)
    {
        try
        {
            await NewDeviceSignInNotifier.EnqueueAsync(
                context, db, redisDb, configuration, dataProtectionProvider, user, deviceSignIn.Device, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger(context)?.LogWarning(exception, "New sign-in notification could not be queued for {UserId}.", user.Id);
        }
    }

    /// <summary>
    /// Zero Trust 2.2: privileged_account=true for super admins and openship-ops-* members, so
    /// the step-up guard can demand a passkey from them in Enforce mode. Zero Trust 2.3:
    /// device_posture_fresh=true only in Enforce mode and only with an enabled device that has a
    /// fresh passing posture report (Warn logs the result).
    /// </summary>
    private async Task<IReadOnlyList<Claim>> ResolveZeroTrustClaimsAsync(HttpContext context, Guid userId, CancellationToken cancellationToken)
    {
        var claims = new List<Claim>();
        if (await passkeyPolicy.IsPrivilegedAsync(userId, cancellationToken))
            claims.Add(new Claim(His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.PrivilegedAccount, "true"));
        if (context.RequestServices?.GetService<His.Hope.IdentityService.Api.Authorization.OperatorDevicePostureGate>() is { } gate &&
            await gate.ShouldIssueFreshPostureClaimAsync(userId, cancellationToken))
            claims.Add(new Claim(His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.DevicePostureFresh, "true"));
        return claims;
    }

    private async Task<string> CompletePendingMfaAsync(
        HttpContext context,
        PendingMfaContext pending,
        User user,
        string authenticationMethod,
        int? failedMfaAttempts = null,
        IReadOnlyCollection<string>? extraMethods = null,
        string? secondFactorMetric = null)
    {
        await DeletePendingMfaAsync(context, pending.PendingId);
        var methods = pending.AuthenticationMethods
            .Append(authenticationMethod)
            .Concat(extraMethods ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var authTime = await SignInAsync(context, user, methods, mfaCompleted: true, context.RequestAborted);
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordSignInCompleted(pending.AuthenticationMethods, secondFactorMetric ?? authenticationMethod,
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.ClientTier(configuration, pending.ReturnUrl));
        var riskRecorder = RiskRecorder(context);
        if (riskRecorder is not null)
            await riskRecorder.RecordAsync(SignInRiskOrigin.From(context), user, new(
                RiskEventTypes.LoginSuccess,
                methods,
                FailedPasswordAttempts: await riskRecorder.TakePendingPrimaryAsync(pending.PendingId),
                FailedMfaAttempts: failedMfaAttempts,
                UnfamiliarDevice: pending.IsUnfamiliarDevice,
                AuthTime: authTime));
        return pending.ReturnUrl;
    }

    // Zero Trust 3.5 R0 (report-only): score the attempt and write the risk event.
    // The recorder never throws, so the sign-in outcome cannot change.
    private static ISignInRiskRecorder? RiskRecorder(HttpContext context) =>
        context.RequestServices?.GetService<ISignInRiskRecorder>();

    private static Task RecordRiskAsync(HttpContext context, User user, SignInRiskAttempt attempt)
    {
        RecordFailureMetric(attempt);
        return RiskRecorder(context)?.RecordAsync(SignInRiskOrigin.From(context), user, attempt) ?? Task.CompletedTask;
    }

    /// <summary>identity_signin_failed_total for a refused attempt (primary or MFA stage); successes are counted where they complete.</summary>
    private static void RecordFailureMetric(SignInRiskAttempt attempt)
    {
        var stage = attempt.EventType switch
        {
            RiskEventTypes.LoginFailed => "primary",
            RiskEventTypes.MfaFailed => "mfa",
            _ => null
        };
        if (stage is null)
            return;
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordSignInFailed(stage, attempt.Outcome switch
        {
            "invalid_password" => "invalid_credentials",
            "locked_out" => "locked",
            "invalid_code" => "mfa_invalid",
            "invalid_recovery_code" => "recovery_code_invalid",
            null => "unknown",
            var outcome => outcome
        });
    }

    /// <summary>
    /// Risk event for a primary failure the password endpoint rejected before reaching this
    /// service. <paramref name="detached"/> keeps the response time independent of the account.
    /// </summary>
    public Task RecordPrimaryFailureAsync(
        HttpContext context, User user, IReadOnlyCollection<string> authenticationMethods, string outcome, bool detached = false)
    {
        var attempt = new SignInRiskAttempt(RiskEventTypes.LoginFailed, authenticationMethods, Outcome: outcome);
        if (!detached)
            return RecordRiskAsync(context, user, attempt);
        RecordFailureMetric(attempt);
        RiskRecorder(context)?.RecordDetached(SignInRiskOrigin.From(context), user, attempt);
        return Task.CompletedTask;
    }

    private async Task<bool> HasRecognizedBrowserSessionAsync(HttpContext context, User user)
    {
        var sessionId = context.Request.Cookies[BrowserSessionCookieName];
        if (string.IsNullOrWhiteSpace(sessionId))
            return false;
        try
        {
            var session = await TryGetLiveSessionAsync(sessionId);
            return session is not null
                && string.Equals(session.UserId, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(session.UserAgentHash, GetUserAgentHash(context), StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // Risk signal only: an unreadable session counts as not recognized, sign-in continues.
            return false;
        }
    }

    private string ResolveSafeReturnUrl(HttpContext context, string? value) =>
        AuthenticationRedirectValidator.ResolveSafeReturnUrl(
            value,
            configuration,
            context.Request.Headers.Referer.FirstOrDefault(),
            ReadSpaOriginHint(context));

    private static string? ReadSpaOriginHint(HttpContext context)
    {
        if (context.Request.HasFormContentType)
        {
            var formValue = context.Request.Form["spaOrigin"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(formValue))
                return formValue;
        }

        return context.Request.Query["spaOrigin"].FirstOrDefault();
    }

    private string CreateRedirectHandle(HttpContext context, string returnUrl)
    {
        var safeReturnUrl = ResolveSafeReturnUrl(context, returnUrl);
        var delimiterIndex = safeReturnUrl.IndexOfAny(['?', '#']);
        return delimiterIndex >= 0 ? safeReturnUrl[..delimiterIndex] : safeReturnUrl;
    }

    private async Task<(string SessionId, bool IsRecognized)> GetOrCreatePendingSessionAsync(
        HttpContext context,
        User user)
    {
        var existingBrowserSession = context.Request.Cookies[BrowserSessionCookieName];
        if (!string.IsNullOrWhiteSpace(existingBrowserSession))
        {
            var existingSession = await TryGetLiveSessionAsync(existingBrowserSession);
              if (existingSession is not null
                  && string.Equals(existingSession.UserId, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)
                  && string.Equals(existingSession.UserAgentHash, GetUserAgentHash(context), StringComparison.Ordinal))
              {
                  AppendBrowserCsrfCookie(context, existingSession.CsrfToken);
                  return (existingBrowserSession, true);
              }
        }

        var sessionId = CreateOpaqueToken();
        var now = DateTimeOffset.UtcNow;
        var pendingSession = new SessionData
        {
            UserId = user.Id.ToString(),
            Jwt = string.Empty,
            RefreshToken = null,
            Permissions = [],
            CsrfToken = CreateOpaqueToken(),
            UserAgentHash = GetUserAgentHash(context),
            IssuedAt = now,
            ExpiresAt = now.Add(PendingMfaLifetime)
        };
        await redisDb.StringSetAsync(
            GetBrowserSessionKey(sessionId),
            JsonSerializer.Serialize(pendingSession),
            PendingMfaLifetime);
          context.Response.Cookies.Append(BrowserSessionCookieName, sessionId, new CookieOptions
          {
           HttpOnly = true,
           Secure = context.Request.IsHttps,
           SameSite = SameSiteMode.Lax,
           Domain = BffHelpers.CookieDomain(configuration),
           Path = "/",
              MaxAge = PendingMfaLifetime
          });
        AppendBrowserCsrfCookie(context, pendingSession.CsrfToken);

          return (sessionId, false);
      }

      private void AppendBrowserCsrfCookie(HttpContext context, string csrfToken)
      {
          if (string.IsNullOrWhiteSpace(csrfToken))
              return;

          context.Response.Cookies.Append(BrowserCsrfCookieName, csrfToken, new CookieOptions
          {
              HttpOnly = false,
              Secure = context.Request.IsHttps,
              SameSite = SameSiteMode.Strict,
              Domain = BffHelpers.CookieDomain(configuration),
              Path = "/",
              MaxAge = PendingMfaLifetime
          });
      }

    private static string CreateOpaqueToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// A browser is familiar when its device cookie matches a trusted, non-revoked known
    /// device (a browser holding the legacy single trusted-device token is migrated into the
    /// registry). Off and Warn also accept a live browser session of the same user and user
    /// agent, as before the registry existed; Enforce accepts only the registry.
    /// </summary>
    private async Task<bool> IsUnfamiliarDeviceAsync(
        HttpContext context,
        User user,
        bool hasRecognizedBrowserSession,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await deviceRegistry.IsTrustedAsync(context, user, cancellationToken))
                return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger(context)?.LogWarning(exception, "Known device lookup failed for {UserId}; treating the browser as unfamiliar.", user.Id);
        }

        return deviceRegistry.Mode == UnfamiliarDeviceMode.Enforce || !hasRecognizedBrowserSession;
    }

    private async Task<SessionData?> TryGetLiveSessionAsync(string sessionId)
    {
        var rawSession = await redisDb.StringGetAsync(GetBrowserSessionKey(sessionId));
        return ParseLiveSession(rawSession);
    }

    private async Task DeletePendingMfaAsync(HttpContext context, string pendingId)
    {
        await redisDb.KeyDeleteAsync(GetPendingMfaKey(pendingId));
        DeletePendingMfaCookies(context);
    }

    private PendingMfaContext? TryResolvePendingMfaContext(
        string pendingId,
        string sessionId,
        Guid? expectedUserId,
        string? requiredUserAgentHash)
    {
        var pending = TryReadPendingMfaSession(pendingId);
        if (pending is null)
            return null;

        if (expectedUserId.HasValue && pending.UserId != expectedUserId.Value)
            return null;

        if (!string.Equals(sessionId, pending.SessionId, StringComparison.Ordinal))
            return null;

        if (requiredUserAgentHash is not null &&
            !string.Equals(requiredUserAgentHash, pending.UserAgentHash, StringComparison.Ordinal))
            return null;

        var session = ParseLiveSession(redisDb.StringGet(GetBrowserSessionKey(sessionId)));
        if (session is null)
            return null;

        if (!string.Equals(session.UserId, pending.UserId.ToString(), StringComparison.OrdinalIgnoreCase))
            return null;

        if (requiredUserAgentHash is not null &&
            !string.Equals(session.UserAgentHash, requiredUserAgentHash, StringComparison.Ordinal))
            return null;

        return new(
            pending.PendingId,
            pending.UserId,
            pending.ReturnUrl,
            pending.IsUnfamiliarDevice,
            pending.AuthenticationMethods,
            pending.CreatedAt,
            pending.SessionId);
    }

    private PendingMfaSessionRecord? TryReadPendingMfaSession(string pendingId)
    {
        var rawPending = redisDb.StringGet(GetPendingMfaKey(pendingId));
        if (!rawPending.HasValue)
            return null;

        try
        {
            var pending = PendingMfaSessionRecord.FromJson(rawPending!);
            return DateTimeOffset.UtcNow - pending.CreatedAt <= PendingMfaLifetime
                ? pending
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static SessionData? ParseLiveSession(RedisValue rawSession)
    {
        if (!rawSession.HasValue)
            return null;

        try
        {
            var session = JsonSerializer.Deserialize<SessionData>((string)rawSession!);
            return session is not null && !session.IsExpired ? session : null;
        }
        catch
        {
            return null;
        }
    }

    private static string GetPendingMfaKey(string pendingId) => $"hishop:oidc-mfa:pending:{pendingId}";

    private static string GetBrowserSessionKey(string sessionId) => $"session:{sessionId}";

    private static string GetUserAgentHash(HttpContext context) =>
        BffHelpers.ComputeSha256(context.Request.Headers.UserAgent.ToString());

    private void DeletePendingMfaCookies(HttpContext context)
    {
        context.Response.Cookies.Delete(CookieName, new CookieOptions { Domain = BffHelpers.CookieDomain(configuration), Path = "/" });
        context.Response.Cookies.Delete(SessionCookieName, new CookieOptions { Domain = BffHelpers.CookieDomain(configuration), Path = "/" });
    }
}
