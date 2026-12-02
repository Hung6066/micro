namespace His.Hope.IdentityService.Application.Interfaces;

/// <summary>
/// Ends every session of a user (access tokens, OpenIddict authorizations and
/// refresh/reference tokens, cached security version) and records the
/// revocation in the audit log. Leaver paths that live outside the API layer,
/// such as the LDAP directory sync, use this so a disabled account cannot keep
/// working until its tokens expire.
/// </summary>
public interface IUserSessionRevoker
{
    /// <param name="userId">The user whose sessions end.</param>
    /// <param name="source">The leaver path, recorded as the audit source (for example <c>ldap-sync</c>).</param>
    /// <param name="reason">Why the sessions were revoked, recorded in the audit entry.</param>
    Task RevokeAllAsync(Guid userId, string source, string reason, CancellationToken ct);
}
