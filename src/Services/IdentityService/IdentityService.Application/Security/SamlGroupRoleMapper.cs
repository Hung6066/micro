namespace His.Hope.IdentityService.Application.Security;

/// <summary>
/// Maps the groups of a SAML assertion to roles. A group grants a mapped role only when one of
/// its components equals the mapping key (case-insensitive): DN-style values such as
/// <c>CN=Doctors,OU=Groups,DC=corp</c> are split on ',' and ';', so <c>CN=Doctors</c> still
/// matches, while <c>CN=DoctorsInTraining</c> or <c>x-AdminStaff-y</c> no longer grant
/// <c>Provider</c> or <c>Admin</c> by containing the key.
/// </summary>
public static class SamlGroupRoleMapper
{
    public static IReadOnlyList<string> SplitGroups(IEnumerable<string> claimValues) =>
        claimValues
            .SelectMany(value => value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();

    public static IReadOnlyList<string> MapRoles(
        IEnumerable<string> groups,
        IReadOnlyDictionary<string, string> groupRoleMapping)
    {
        var groupSet = groups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return groupRoleMapping
            .Where(mapping => groupSet.Contains(mapping.Key.Trim()))
            .Select(mapping => mapping.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
