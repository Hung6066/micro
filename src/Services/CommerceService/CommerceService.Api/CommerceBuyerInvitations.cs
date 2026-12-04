using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.SharedKernel.Authorization;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Api;

public sealed class CommerceBuyerInvitationOptions
{
    public const string SectionName = "Commerce:BuyerInvitations";

    /// <summary>IdentityService base URL, e.g. http://identity-service:8080. Empty: invitations are off.</summary>
    public string IdentityBaseUrl { get; set; } = "";

    /// <summary>OIDC token endpoint for the client-credentials grant. Empty: {IdentityBaseUrl}/connect/token.</summary>
    public string TokenEndpoint { get; set; } = "";

    public string ClientId { get; set; } = "";

    /// <summary>From Vault / service env, never from appsettings.</summary>
    public string ClientSecret { get; set; } = "";

    /// <summary>Tenant buyer accounts get membership of (the buyer app's tenant).</summary>
    public string BuyerTenantKey { get; set; } = "manufacturing";

    public bool Configured =>
        !string.IsNullOrWhiteSpace(IdentityBaseUrl) &&
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    public string ResolvedTokenEndpoint =>
        string.IsNullOrWhiteSpace(TokenEndpoint) ? $"{IdentityBaseUrl.TrimEnd('/')}/connect/token" : TokenEndpoint;
}

public sealed record BuyerInvitationRequest(string Email, string? DisplayName, string Role, decimal? SpendingLimit);

public sealed record ProvisionedBuyerAccount(string UserId, bool Created, bool ActivationSent);

public interface ICommerceBuyerAccountProvisioner
{
    /// <summary>Finds or creates the person's buyer account in IdentityService; error code on failure.</summary>
    Task<(ProvisionedBuyerAccount? Account, string? Error)> ProvisionAsync(string email, string? displayName, string companyName, CancellationToken cancellationToken);
}

/// <summary>Calls IdentityService's buyer-account provisioning endpoint with a client-credentials token.</summary>
public sealed class IdentityBuyerAccountProvisioner(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<CommerceBuyerInvitationOptions> options,
    ILogger<IdentityBuyerAccountProvisioner> logger) : ICommerceBuyerAccountProvisioner
{
    public const string HttpClientName = "commerce-identity-provisioning";
    private const string Scope = "identity.buyer-accounts.provision";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    public async Task<(ProvisionedBuyerAccount? Account, string? Error)> ProvisionAsync(string email, string? displayName, string companyName, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (!settings.Configured)
            return (null, "invitations_not_configured");

        var client = httpClientFactory.CreateClient(HttpClientName);
        var token = await TokenAsync(client, settings, cancellationToken);
        if (token is null)
            return (null, "identity_unavailable");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.IdentityBaseUrl.TrimEnd('/')}/api/v1/provisioning/buyer-accounts")
        {
            Content = JsonContent.Create(new { email, displayName, tenantKey = settings.BuyerTenantKey, companyName }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("Buyer account provisioning failed with {Status}: {Body}", (int)response.StatusCode, body.Length > 500 ? body[..500] : body);
            return (null, response.StatusCode switch
            {
                System.Net.HttpStatusCode.BadRequest => "invalid_email",
                System.Net.HttpStatusCode.Conflict => "account_inactive",
                _ => "identity_unavailable",
            });
        }
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        return (new ProvisionedBuyerAccount(
            root.GetProperty("userId").GetString()!,
            root.GetProperty("created").GetBoolean(),
            root.TryGetProperty("activationSent", out var sent) && sent.GetBoolean()), null);
    }

    private async Task<string?> TokenAsync(HttpClient client, CommerceBuyerInvitationOptions settings, CancellationToken cancellationToken)
    {
        if (_token is not null && _tokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            return _token;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null && _tokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                return _token;
            using var response = await client.PostAsync(settings.ResolvedTokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
                ["scope"] = Scope,
            }), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Client-credentials token request for buyer provisioning failed with {Status}", (int)response.StatusCode);
                return null;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            _token = document.RootElement.GetProperty("access_token").GetString();
            var lifetime = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 300;
            _tokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// Inviting people into a buyer company (step 3): an operator for any company, a company admin for their own.
/// The person gets (or keeps) their account, joins the company with a role, and a new account receives an
/// activation e-mail from IdentityService.
/// </summary>
internal static class CommerceBuyerInvitationEndpoints
{
    public static void MapCommerceBuyerInvitationEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapPost("/admin/organizations/{organizationId:guid}/invitations", (Guid organizationId, HttpContext context, BuyerInvitationRequest request) =>
            InviteAsync(context, organizationId, request))
            .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        commerce.MapPost("/organization/invitations", async (HttpContext context, CommerceBuyerContextResolver buyers, BuyerInvitationRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.Organization is not { } organization || buyer.Role != BuyerMemberRoles.Admin || !buyer.OrganizationActive)
                return Problem(StatusCodes.Status403Forbidden, "company_admin_required");
            if (buyers.AdminNeedsMfa(context, buyer))
                return CommerceBuyerContextResolver.Problem("mfa_required");
            return await InviteAsync(context, organization.Id, request);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerWrite, AuthorizationPolicyNames.Permissions.CommerceProfileManage);

        commerce.MapGet("/organization/members", async (HttpContext context, CommerceBuyerContextResolver buyers, ICommerceOrganizationPersistence store) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.Organization is not { } organization || buyer.Role != BuyerMemberRoles.Admin)
                return Problem(StatusCodes.Status403Forbidden, "company_admin_required");
            if (buyers.AdminNeedsMfa(context, buyer))
                return CommerceBuyerContextResolver.Problem("mfa_required");
            return Results.Ok(new { items = await store.ListMembersAsync(organization.Id, tenantKey, context.RequestAborted) });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceProfileManage);
    }

    private static async Task<IResult> InviteAsync(HttpContext context, Guid organizationId, BuyerInvitationRequest request)
    {
        var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
        if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
        var role = (request.Role ?? "").Trim().ToLowerInvariant();
        var email = (request.Email ?? "").Trim();
        if (!BuyerMemberRoles.All.Contains(role) || email.Length is 0 or > 256 || !email.Contains('@') || request.SpendingLimit is < 0 || (request.DisplayName ?? "").Length > 200)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["A valid e-mail, a role (admin, approver, purchaser, viewer) and a non-negative spending limit are required."] });

        var services = context.RequestServices;
        var store = services.GetRequiredService<ICommerceOrganizationPersistence>();
        var organization = await store.GetAsync(organizationId, tenantKey, context.RequestAborted);
        if (organization is null) return Problem(StatusCodes.Status404NotFound, "not_found");

        var (account, error) = await services.GetRequiredService<ICommerceBuyerAccountProvisioner>()
            .ProvisionAsync(email, request.DisplayName, organization.LegalName, context.RequestAborted);
        if (account is null)
            return Problem(error == "invitations_not_configured" ? StatusCodes.Status503ServiceUnavailable
                : error is "invalid_email" ? StatusCodes.Status400BadRequest
                : error is "account_inactive" ? StatusCodes.Status409Conflict
                : StatusCodes.Status502BadGateway, error!);

        var member = await store.UpsertMemberAsync(organizationId, tenantKey, account.UserId, role, request.SpendingLimit, context.RequestAborted);
        services.GetService<CommerceBuyerContextResolver>()?.Forget(tenantKey, account.UserId);

        // Operators find the person in "B2B customers" right away, before their first sign-in.
        var profiles = services.GetRequiredService<ICommerceProfilePersistence>();
        var profile = await profiles.GetProfileAsync(tenantKey, account.UserId, email, context.RequestAborted);
        if (string.IsNullOrWhiteSpace(profile.CompanyName) || (account.Created && !string.IsNullOrWhiteSpace(request.DisplayName)))
            await profiles.SaveProfileAsync(profile with
            {
                DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? profile.DisplayName : request.DisplayName.Trim(),
                CompanyName = string.IsNullOrWhiteSpace(profile.CompanyName) ? organization.LegalName : profile.CompanyName,
                TaxCode = string.IsNullOrWhiteSpace(profile.TaxCode) ? organization.TaxCode : profile.TaxCode,
            }, context.RequestAborted);

        return Results.Ok(new { member, account.Created, account.ActivationSent });
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
