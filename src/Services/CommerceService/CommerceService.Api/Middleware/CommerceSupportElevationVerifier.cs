namespace His.Hope.CommerceService.Api.Middleware;

/// <summary>
/// Confirms that a support elevation id sent on a cross-tenant commerce write was approved in
/// IdentityService for this operator, source tenant and target tenant, and has not expired.
/// </summary>
public interface ICommerceSupportElevationVerifier
{
    Task<bool> IsApprovedAsync(
        HttpContext context,
        Guid elevationId,
        string sourceTenant,
        string targetTenant,
        CancellationToken cancellationToken);
}

/// <summary>
/// Default verifier: Commerce has no access to IdentityService's support elevations, so it
/// cannot prove an elevation id is real. Refusing every id is the only safe answer; a header
/// that merely parses as a GUID must never unlock a cross-tenant write.
/// </summary>
public sealed class DenyUnverifiableSupportElevationVerifier : ICommerceSupportElevationVerifier
{
    public Task<bool> IsApprovedAsync(
        HttpContext context,
        Guid elevationId,
        string sourceTenant,
        string targetTenant,
        CancellationToken cancellationToken) => Task.FromResult(false);
}
