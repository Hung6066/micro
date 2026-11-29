using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Authorization;

public enum PrivilegedPasskeyMode
{
    /// <summary>No passkey rule for privileged accounts.</summary>
    Off,
    /// <summary>Privileged sign-ins without a passkey are logged and counted, nothing is refused.</summary>
    Warn,
    /// <summary>A privileged account that has a passkey must use it; sensitive actions need a passkey.</summary>
    Enforce
}

public sealed record PrivilegedAccount(
    Guid UserId, string? Email, bool IsSuperAdmin, IReadOnlyList<string> Groups, int Passkeys, bool HasTotp, DateTime? LastLoginAt);

/// <summary>
/// Zero Trust 2.2: super admins and members of the operations groups
/// (<c>openship-ops-*</c>) authenticate with a phishing-resistant passkey; a
/// one-time code is only the fallback for an account that has no passkey yet.
/// </summary>
public sealed class PrivilegedPasskeyPolicy(IdentityDbContext db, IConfiguration configuration)
{
    public const string ModeKey = "Security:PrivilegedPasskey:Mode";

    public PrivilegedPasskeyMode Mode => ResolveMode(configuration);

    public static PrivilegedPasskeyMode ResolveMode(IConfiguration? configuration) =>
        Enum.TryParse<PrivilegedPasskeyMode>(configuration?[ModeKey], ignoreCase: true, out var mode)
            ? mode
            : PrivilegedPasskeyMode.Warn;

    private string GroupPrefix => configuration["Security:PrivilegedPasskey:GroupPrefix"] is { Length: > 0 } prefix
        ? prefix
        : "openship-ops-";

    private HashSet<Guid> SuperAdminIds => (configuration.GetSection("Identity:SuperAdmin:UserIds").Get<string[]>() ?? [])
        .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
        .Where(id => id != Guid.Empty)
        .ToHashSet();

    public async Task<bool> IsPrivilegedAsync(Guid userId, CancellationToken ct = default)
    {
        if (SuperAdminIds.Contains(userId))
            return true;
        var prefix = GroupPrefix;
        return await (
            from membership in db.IamGroupMemberships.AsNoTracking()
            join grp in db.IamGroups.AsNoTracking() on membership.GroupId equals grp.Id
            where membership.UserId == userId && grp.IsActive && grp.Key.StartsWith(prefix)
            select membership.Id).AnyAsync(ct);
    }

    public Task<int> PasskeyCountAsync(Guid userId, CancellationToken ct = default)
    {
        var key = userId.ToString();
        return db.PasskeyCredentials.AsNoTracking().CountAsync(item => item.UserId == key, ct);
    }

    /// <summary>Every privileged account with its passkey state (scorecard and quarterly review).</summary>
    public async Task<IReadOnlyList<PrivilegedAccount>> ListAsync(CancellationToken ct = default)
    {
        var prefix = GroupPrefix;
        var superAdmins = SuperAdminIds;
        var memberships = await (
            from membership in db.IamGroupMemberships.AsNoTracking()
            join grp in db.IamGroups.AsNoTracking() on membership.GroupId equals grp.Id
            where grp.IsActive && grp.Key.StartsWith(prefix)
            select new { membership.UserId, grp.Key }).ToListAsync(ct);
        var ids = memberships.Select(item => item.UserId).Concat(superAdmins).Distinct().ToArray();
        if (ids.Length == 0)
            return [];

        var keys = ids.Select(id => id.ToString()).ToArray();
        var users = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id) && user.IsActive)
            .Select(user => new { user.Id, user.Email, user.LastLoginAt }).ToListAsync(ct);
        var passkeys = await db.PasskeyCredentials.AsNoTracking().Where(item => keys.Contains(item.UserId))
            .GroupBy(item => item.UserId).Select(group => new { UserId = group.Key, Count = group.Count() }).ToListAsync(ct);
        var totp = await db.UserMfas.AsNoTracking().Where(item => ids.Contains(item.UserId) && item.IsEnabled)
            .Select(item => item.UserId).ToListAsync(ct);

        return users.Select(user => new PrivilegedAccount(
                user.Id,
                user.Email,
                superAdmins.Contains(user.Id),
                memberships.Where(item => item.UserId == user.Id).Select(item => item.Key).Distinct().OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                passkeys.FirstOrDefault(item => item.UserId == user.Id.ToString())?.Count ?? 0,
                totp.Contains(user.Id),
                user.LastLoginAt))
            .OrderBy(account => account.Email, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
