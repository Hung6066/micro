using System.Security.Claims;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.SharedKernel.Protocol;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.IdentityService.Api.DbAccess;

/// <summary>
/// Session token for db-access-gateway (contract section 16): a JWT signed with the key published at
/// <c>/.well-known/jwks</c>, <c>aud=db-access</c>, lifetime at most 15 minutes and never past the grant.
/// It never reaches the browser: the BFF mints a fresh one for every gateway call. A tenant-scoped grant adds
/// <c>tenant_key</c> (section 20); the claim is absent, not null, on every other grant.
/// </summary>
public sealed class DbAccessSessionTokenIssuer(
    IVaultKeyProvider keys, IConfiguration configuration, IOptionsMonitor<DbAccessOptions> options, TimeProvider clock)
{
    /// <summary>amr values the gateway accepts as a second factor.</summary>
    private static readonly HashSet<string> GatewayMfaAmr = new(StringComparer.OrdinalIgnoreCase) { "mfa", "otp", "passkey", "hwk" };

    public sealed record IssuedToken(string Token, DateTimeOffset ExpiresAt);

    /// <summary>The <c>amr</c> to put in the token, or null when the caller's session has no second factor.</summary>
    public static string[]? ResolveAmr(ClaimsPrincipal user)
    {
        if (!StepUpAuthenticationGuard.HasMfa(user))
            return null;
        var raw = user.FindAll(HisHopeProtocolConstants.Claims.AuthenticationMethod).Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
        var factors = AssuranceClaimResolver.ResolveFactors(user);
        // Normalize the vocabulary for the gateway (webauthn -> passkey, totp/device_approval -> mfa).
        if (factors.Contains("passkey")) raw.Add("passkey");
        if (!raw.Any(GatewayMfaAmr.Contains)) raw.Add("mfa");
        return raw.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<IssuedToken?> IssueAsync(ClaimsPrincipal user, DbAccessGrant grant, string email, CancellationToken ct)
    {
        var amr = ResolveAmr(user);
        if (amr is null || grant.ExpiresAt is not { } grantEnd)
            return null;
        var now = clock.GetUtcNow();
        var settings = options.CurrentValue;
        var lifetime = TimeSpan.FromMinutes(Math.Clamp(settings.SessionTokenMinutes, 1, 15));
        var expires = now + lifetime;
        var end = new DateTimeOffset(DateTime.SpecifyKind(grantEnd, DateTimeKind.Utc));
        if (end < expires) expires = end;
        if (expires <= now)
            return null;

        var claims = new Dictionary<string, object>
        {
            ["sub"] = grant.RequestedBy.ToString("D"),
            ["email"] = email,
            ["amr"] = amr,
            ["grant_id"] = grant.Id.ToString("D"),
            ["db"] = grant.DbName,
            ["level"] = grant.Level,
            ["export"] = grant.Export,
            ["jti"] = Guid.NewGuid().ToString("N"),
        };
        if (grant.TenantKey is { } tenantKey)
            claims["tenant_key"] = tenantKey;
        if (long.TryParse(user.FindFirst("auth_time")?.Value, out var authTime))
            claims["auth_time"] = authTime;

        var key = await keys.GetSigningKeyAsync(ct);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = configuration["OpenIddict:Issuer"],
            Audience = settings.TokenAudience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime.AddSeconds(-5),
            Expires = expires.UtcDateTime,
            Claims = claims,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        };
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
        return new IssuedToken(token, expires);
    }
}
