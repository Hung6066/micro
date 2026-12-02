using FluentAssertions;
using His.Hope.IdentityService.Application.Authorization;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.SharedKernel.Authorization;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.Tests;

public sealed class EffectivePermissionResolverTests
{
    [Fact]
    public async Task Resolves_every_source_with_provenance_and_reports_removals()
    {
        await using var db = TestApplicationDbContext.Create();
        var userId = Guid.NewGuid();
        var role = new Role { Id = Guid.NewGuid(), Name = "Clinician" };
        var scope = new IamScope { Key = "tenant-a" };
        var group = new IamGroup { Key = "night-shift", DisplayName = "Night shift", ScopeId = scope.Id };
        var inactiveGroup = new IamGroup { Key = "retired", ScopeId = scope.Id, IsActive = false };
        var groupSet = new IamPermissionSet
        {
            Key = "ward", DisplayName = "Ward access", ScopeId = scope.Id,
            LifecycleStatus = AuthorizationConstants.LifecycleStatuses.Published,
            PermissionsJson = "[\"patients.create\",\"patients.view\",\"unknownsvc.read\"]"
        };
        var directSet = new IamPermissionSet
        {
            Key = "direct", ScopeId = scope.Id,
            LifecycleStatus = AuthorizationConstants.LifecycleStatuses.Published,
            PermissionsJson = "[\"patients.update\"]"
        };
        var draftSet = new IamPermissionSet
        {
            Key = "draft", ScopeId = scope.Id, LifecycleStatus = "draft", PermissionsJson = "[\"patients.delete\"]"
        };
        var breakGlass = new BreakGlassRequest
        {
            Id = Guid.NewGuid(), SubjectUserId = userId, PermissionCode = "patients.export",
            Status = "approved", ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        var boundary = new IamPermissionBoundary
        {
            PrincipalId = userId, PrincipalType = AuthorizationConstants.PrincipalTypes.Human, ScopeId = scope.Id,
            AllowedPermissionsJson = "[\"patients.view\",\"patients.update\",\"patients.export\",\"unknownsvc.read\"]",
            ResourceConstraintsJson = "{\"facility\":\"A\"}"
        };
        db.Roles.Add(role);
        db.IamServiceDefinitions.Add(new IamServiceDefinition { Key = "patients", PermissionPrefix = "patients" });
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = "patients.view" });
        db.IamScopes.Add(scope);
        db.IamGroups.AddRange(group, inactiveGroup);
        db.IamGroupMemberships.AddRange(
            new IamGroupMembership { GroupId = group.Id, UserId = userId },
            new IamGroupMembership { GroupId = inactiveGroup.Id, UserId = userId });
        db.IamPermissionSets.AddRange(groupSet, directSet, draftSet);
        db.IamPermissionSetAssignments.AddRange(
            Assignment(groupSet.Id, group.Id, AuthorizationConstants.PrincipalTypes.Group, scope.Id),
            Assignment(groupSet.Id, inactiveGroup.Id, AuthorizationConstants.PrincipalTypes.Group, scope.Id),
            Assignment(directSet.Id, userId, AuthorizationConstants.PrincipalTypes.Human, scope.Id),
            Assignment(draftSet.Id, userId, AuthorizationConstants.PrincipalTypes.Human, scope.Id));
        db.BreakGlassRequests.AddRange(breakGlass, new BreakGlassRequest
        {
            Id = Guid.NewGuid(), SubjectUserId = userId, PermissionCode = "patients.delete",
            Status = "approved", ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
        });
        db.IamPermissionBoundaries.Add(boundary);
        await db.SaveChangesAsync();

        var result = await EffectivePermissionResolver.ResolveForUserAsync(db, userId, ["Clinician"], null, CancellationToken.None);

        result.Permissions.Should().BeEquivalentTo("patients.view", "patients.update", "patients.export");
        var view = result.Granted.Single(grant => grant.Code == "patients.view");
        view.Sources.Should().BeEquivalentTo(new[]
        {
            new EffectivePermissionSource(EffectivePermissionSourceKinds.Role, role.Id.ToString("D"), "Clinician"),
            new EffectivePermissionSource(EffectivePermissionSourceKinds.PermissionSet, groupSet.Id.ToString("D"), "Ward access",
                group.Id.ToString("D"), "Night shift", DateTime.MaxValue)
        }, options => options.Excluding(source => source.ExpiresAt));
        result.Granted.Single(grant => grant.Code == "patients.export").Sources.Should().ContainSingle()
            .Which.Should().Match<EffectivePermissionSource>(source =>
                source.Kind == EffectivePermissionSourceKinds.BreakGlass && source.Id == breakGlass.Id.ToString("D"));

        result.Removed.Should().ContainSingle(item => item.Code == "patients.create")
            .Which.RemovedBy.Should().Be(new EffectivePermissionRemoval(EffectivePermissionRemovalReasons.Boundary, boundary.Id.ToString("D")));
        result.Removed.Should().ContainSingle(item => item.Code == "unknownsvc.read")
            .Which.RemovedBy.Reason.Should().Be(EffectivePermissionRemovalReasons.Catalog);
        result.Removed.Select(item => item.Code).Should().NotContain("patients.delete", "draft sets and expired break-glass are not grants");
        result.ResourceConstraintsJson.Should().Equal("{\"facility\":\"A\"}");
        result.AppliedBoundaryIds.Should().Equal(boundary.Id);
    }

    [Fact]
    public async Task Malformed_boundary_denies_everything()
    {
        await using var db = TestApplicationDbContext.Create();
        var userId = Guid.NewGuid();
        var role = new Role { Id = Guid.NewGuid(), Name = "Clinician" };
        var boundary = new IamPermissionBoundary
        {
            PrincipalId = userId, PrincipalType = AuthorizationConstants.PrincipalTypes.Human, AllowedPermissionsJson = "not-json"
        };
        db.Roles.Add(role);
        db.IamServiceDefinitions.Add(new IamServiceDefinition { Key = "patients", PermissionPrefix = "patients" });
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = "patients.view" });
        db.IamPermissionBoundaries.Add(boundary);
        await db.SaveChangesAsync();

        var result = await EffectivePermissionResolver.ResolveForUserAsync(db, userId, ["Clinician"], null, CancellationToken.None);

        result.Permissions.Should().BeEmpty();
        result.Removed.Should().ContainSingle().Which.RemovedBy.Should()
            .Be(new EffectivePermissionRemoval(EffectivePermissionRemovalReasons.MalformedBoundary, boundary.Id.ToString("D")));
        result.AppliedBoundaryIds.Should().BeEmpty();
    }

    [Fact]
    public async Task Token_permissions_of_configured_super_admins_keep_only_control_plane_codes()
    {
        await using var db = TestApplicationDbContext.Create();
        var userId = Guid.NewGuid();
        var role = new Role { Id = Guid.NewGuid(), Name = "Admin" };
        db.Roles.Add(role);
        db.IamServiceDefinitions.Add(new IamServiceDefinition { Key = "patients", PermissionPrefix = "patients" });
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = role.Id, PermissionCode = HisHopePermissions.Admin.RolesRead },
            new RolePermission { RoleId = role.Id, PermissionCode = "patients.view" });
        await db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:SuperAdmin:UserIds:0"] = userId.ToString("D")
        }).Build();

        var superAdmin = await EffectivePermissionResolver.ResolveTokenPermissionsAsync(
            db, configuration, userId, ["Admin"], null, CancellationToken.None);
        var regular = await EffectivePermissionResolver.ResolveTokenPermissionsAsync(
            db, new ConfigurationBuilder().Build(), userId, ["Admin"], null, CancellationToken.None);

        superAdmin.Permissions.Should().Equal(HisHopePermissions.Admin.RolesRead);
        superAdmin.Removed.Should().ContainSingle().Which.RemovedBy.Reason
            .Should().Be(EffectivePermissionRemovalReasons.PrivilegedIdentityBoundary);
        regular.Permissions.Should().BeEquivalentTo(HisHopePermissions.Admin.RolesRead, "patients.view");
    }

    private static IamPermissionSetAssignment Assignment(Guid setId, Guid principalId, string principalType, Guid scopeId) => new()
    {
        PermissionSetId = setId,
        PrincipalId = principalId,
        PrincipalType = principalType,
        ScopeId = scopeId,
        Status = AuthorizationConstants.LifecycleStatuses.Active
    };
}
