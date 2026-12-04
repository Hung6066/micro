using His.Hope.Authorization;
using His.Hope.IdentityService.Application.Security;
using His.Hope.IdentityService.Domain.Constants;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

public sealed class SupportElevationVerificationOptions
{
    public const string SectionName = "Identity:SupportElevationVerification";
    public const string Scope = "identity.support-elevations.verify";

    /// <summary>Workload clients allowed to ask (e.g. the CommerceService client). Empty: the endpoint is off.</summary>
    public string[] AllowedClientIds { get; set; } = [];
}

public sealed record SupportElevationVerificationRequest(
    Guid ElevationId,
    string OperatorUserId,
    string SourceTenant,
    string TargetTenant,
    string[] Permissions);

/// <summary>
/// Lets another service confirm a support elevation id it received in <c>X-Support-Elevation-Id</c>: approved,
/// not expired, for this operator, this source and target tenant, and granting every permission the write needs.
/// Answers only yes/no and the expiry; reveals nothing about elevations of other operators.
/// </summary>
public static class SupportElevationVerificationEndpoints
{
    public const string Route = His.Hope.Contracts.Identity.IdentityApiRoutes.ApiV1 + "/internal/support-elevations/verify";

    public static void MapSupportElevationVerificationEndpoints(this WebApplication app)
    {
        app.MapPost(Route, async (
            SupportElevationVerificationRequest request,
            HttpContext http,
            IdentityDbContext db,
            Microsoft.Extensions.Options.IOptions<SupportElevationVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAllowedCaller(http.User, options.Value))
                return Results.Forbid();
            if (request.ElevationId == Guid.Empty || !Guid.TryParse(request.OperatorUserId, out var operatorUserId) ||
                string.IsNullOrWhiteSpace(request.SourceTenant) || string.IsNullOrWhiteSpace(request.TargetTenant) ||
                request.Permissions is not { Length: > 0 and <= 20 })
                return Results.Ok(new { approved = false });

            var elevation = await db.SupportElevations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.ElevationId, ct);
            var approved = elevation is not null && SupportElevationVerification.Approves(
                elevation.Status, elevation.OperatorUserId, elevation.ExpiresAt, elevation.SourceTenant, elevation.TargetTenant,
                elevation.PermissionsJson, IdentityWorkflowStatuses.SupportElevation.Approved,
                operatorUserId, request.SourceTenant.Trim(), request.TargetTenant.Trim(), request.Permissions, DateTime.UtcNow);
            return Results.Ok(approved
                ? new { approved = true, expiresAt = (DateTime?)DateTime.SpecifyKind(elevation!.ExpiresAt, DateTimeKind.Utc) }
                : new { approved = false, expiresAt = (DateTime?)null });
        })
        .RequireAuthorization();
    }

    internal static bool IsAllowedCaller(System.Security.Claims.ClaimsPrincipal principal, SupportElevationVerificationOptions settings) =>
        BuyerProvisioningCallerRule.IsAllowed(
            principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
            principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value,
            principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            settings.AllowedClientIds,
            SupportElevationVerificationOptions.Scope,
            AuthorizationConstants.PrincipalTypes.Workload);
}
