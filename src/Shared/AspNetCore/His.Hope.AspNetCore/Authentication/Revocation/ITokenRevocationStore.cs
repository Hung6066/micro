namespace His.Hope.AspNetCore.Authentication.Revocation;

/// <summary>What the revocation check asks the store about one token.</summary>
/// <param name="Subject">The token's <c>sub</c>, or null.</param>
/// <param name="TokenId">The token's <c>jti</c>, or null.</param>
/// <param name="KnownDeviceId">The token's <c>known_device_id</c>, or null.</param>
public sealed record TokenRevocationQuery(string? Subject, string? TokenId, Guid? KnownDeviceId);

/// <summary>Revocation state IdentityService has recorded for the parts of one token.</summary>
/// <param name="TokenIdRevoked">The jti is on the token blacklist.</param>
/// <param name="UserTokensRevokedAt">Tokens of the subject issued at or before this time are revoked.</param>
/// <param name="DeviceTokensRevokedAt">Tokens of the known device issued at or before this time are revoked.</param>
public sealed record TokenRevocationState(
    bool TokenIdRevoked,
    DateTimeOffset? UserTokensRevokedAt,
    DateTimeOffset? DeviceTokensRevokedAt)
{
    public static readonly TokenRevocationState None = new(false, null, null);
}

/// <summary>
/// Reads IdentityService's revocation state. Implementations must answer with at most one
/// round trip to the backing store and throw when the store cannot be read.
/// </summary>
public interface ITokenRevocationStore
{
    Task<TokenRevocationState> ReadAsync(TokenRevocationQuery query, CancellationToken cancellationToken);
}
