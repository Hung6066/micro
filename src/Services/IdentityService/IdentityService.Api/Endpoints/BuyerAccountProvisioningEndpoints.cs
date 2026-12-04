using System.Net.Mail;
using System.Security.Cryptography;
using His.Hope.Authorization;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

public sealed class BuyerAccountProvisioningOptions
{
    public const string SectionName = "Identity:BuyerProvisioning";
    public const string Scope = "identity.buyer-accounts.provision";

    /// <summary>Workload clients allowed to call (e.g. the CommerceService client). Empty: the endpoint is off.</summary>
    public string[] AllowedClientIds { get; set; } = [];

    /// <summary>Tenants a buyer account may be given membership of (end-user portals only).</summary>
    public string[] TenantKeys { get; set; } = ["manufacturing"];

    /// <summary>Buyer app page that sets the first password, e.g. https://nacoms.com.vn/account/activate.</summary>
    public string ActivationUrl { get; set; } = "";
}

public sealed record BuyerAccountRequest(string Email, string? DisplayName, string TenantKey, string? CompanyName);

/// <summary>
/// Step 3 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md: CommerceService invites a person into a
/// buyer company. Finds the account by e-mail or creates it without any role and without a usable password, gives
/// it membership of the buyer tenant, and e-mails a link to set the first password. Never grants roles, operator
/// portals or other tenants. Only workload tokens with the provisioning scope from an allowed client may call it.
/// </summary>
public static class BuyerAccountProvisioningEndpoints
{
    public const string Route = His.Hope.Contracts.Identity.IdentityApiRoutes.ApiV1 + "/provisioning/buyer-accounts";

    public static void MapBuyerAccountProvisioningEndpoints(this WebApplication app)
    {
        app.MapPost(Route, async (
            BuyerAccountRequest request,
            HttpContext http,
            UserManager<User> userManager,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            Microsoft.Extensions.Options.IOptions<BuyerAccountProvisioningOptions> options,
            ILogger<BuyerAccountProvisioningOptions> logger,
            CancellationToken ct) =>
        {
            var settings = options.Value;
            if (!IsAllowedCaller(http.User, settings))
                return Results.Forbid();

            var email = (request.Email ?? "").Trim();
            if (!MailAddress.TryCreate(email, out var parsed) || !string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase) || email.Length > 256)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["A valid e-mail address is required."] });
            var tenantKey = (request.TenantKey ?? "").Trim();
            if (!settings.TenantKeys.Contains(tenantKey, StringComparer.OrdinalIgnoreCase))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "tenant_not_allowed" });

            var user = await userManager.FindByEmailAsync(email);
            var created = false;
            if (user is null)
            {
                var name = (request.DisplayName ?? "").Trim();
                var space = name.LastIndexOf(' ');
                user = new User
                {
                    Id = Guid.NewGuid(),
                    UserName = email,
                    Email = email,
                    EmailConfirmed = false,
                    FirstName = space > 0 ? name[(space + 1)..] : name,
                    LastName = space > 0 ? name[..space] : "",
                    IsActive = true,
                    PasswordChangeRequired = false,
                };
                // A random password nobody knows: the person sets their own through the e-mailed link.
                var result = await userManager.CreateAsync(user, RandomPassword());
                if (!result.Succeeded)
                    return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: string.Join("; ", result.Errors.Select(e => e.Description)),
                        extensions: new Dictionary<string, object?> { ["errorCode"] = "buyer_account_rejected" });
                created = true;
            }
            else if (!user.IsActive)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "account_inactive" });
            }

            var hasMembership = await db.UserClaims.AnyAsync(claim => claim.UserId == user.Id &&
                claim.ClaimType == IamTenantScopeResolver.TenantMembershipClaimType &&
                claim.ClaimValue != null && claim.ClaimValue.ToLower() == tenantKey.ToLower(), ct);
            if (!hasMembership)
            {
                db.UserClaims.Add(new IdentityUserClaim<Guid>
                {
                    UserId = user.Id,
                    ClaimType = IamTenantScopeResolver.TenantMembershipClaimType,
                    ClaimValue = tenantKey,
                });
                await db.SaveChangesAsync(ct);
            }

            var activationSent = false;
            if (created && !string.IsNullOrWhiteSpace(settings.ActivationUrl))
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(user);
                var link = $"{settings.ActivationUrl}?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
                var company = string.IsNullOrWhiteSpace(request.CompanyName) ? "" : $" cho {request.CompanyName.Trim()}";
                await IdentityEmailOutbox.EnqueueAsync(redis.GetDatabase(), new IdentityEmailMessage(
                    email,
                    "Kích hoạt tài khoản mua hàng Nacoms",
                    $"Bạn được mời mua hàng trên Nacoms{company}.\n\nĐặt mật khẩu để kích hoạt tài khoản (liên kết có hạn sử dụng):\n{link}\n\nNếu bạn không chờ lời mời này, hãy bỏ qua e-mail.",
                    "buyer_activation",
                    user.Id,
                    DateTimeOffset.UtcNow));
                activationSent = true;
            }

            var caller = http.User.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                         ?? http.User.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
            logger.LogInformation(
                "Buyer account {UserId} provisioned for tenant {TenantKey} by client {ClientId} (created={Created}, membershipAdded={MembershipAdded})",
                user.Id, tenantKey, caller, created, !hasMembership);
            return Results.Ok(new { userId = user.Id, created, membershipAdded = !hasMembership, activationSent });
        })
        .RequireAuthorization();
    }

    internal static bool IsAllowedCaller(System.Security.Claims.ClaimsPrincipal principal, BuyerAccountProvisioningOptions settings) =>
        His.Hope.IdentityService.Application.Security.BuyerProvisioningCallerRule.IsAllowed(
            principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
            principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value,
            principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            settings.AllowedClientIds,
            BuyerAccountProvisioningOptions.Scope,
            AuthorizationConstants.PrincipalTypes.Workload);

    private static string RandomPassword()
    {
        // 32 random bytes plus one character of each class the password policy asks for.
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "aA1!";
    }
}
