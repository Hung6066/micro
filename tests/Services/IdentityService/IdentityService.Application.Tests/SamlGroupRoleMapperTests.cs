using FluentAssertions;
using His.Hope.IdentityService.Application.Security;
using Xunit;

namespace IdentityService.Application.Tests;

public sealed class SamlGroupRoleMapperTests
{
    private static readonly Dictionary<string, string> Mapping = new()
    {
        ["CN=Doctors"] = "Provider",
        ["CN=AdminStaff"] = "Admin",
    };

    [Fact]
    public void Dn_groups_map_by_their_cn_component()
    {
        var groups = SamlGroupRoleMapper.SplitGroups(["CN=Doctors,OU=Groups,DC=corp", "cn=adminstaff;OU=Groups"]);

        SamlGroupRoleMapper.MapRoles(groups, Mapping).Should().BeEquivalentTo("Provider", "Admin");
    }

    [Theory]
    [InlineData("CN=DoctorsInTraining,OU=Groups")]
    [InlineData("x-CN=AdminStaff-y")]
    [InlineData("CN=AdminStaffReadOnly")]
    public void A_group_that_only_contains_a_key_grants_nothing(string group)
    {
        SamlGroupRoleMapper.MapRoles(SamlGroupRoleMapper.SplitGroups([group]), Mapping).Should().BeEmpty();
    }
}
