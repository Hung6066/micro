using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.OpenIddict;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// The IAM analyzer must report exactly what a user's access token carries:
/// role permissions, permission sets assigned through a group, break-glass
/// grants, all intersected with the user's permission boundary.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class EffectiveAccessAnalyzerTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Analyzer_and_simulator_match_the_token_claims_for_every_grant_source()
    {
        var subject = await SeedSubjectAsync();
        var tokenPermissions = await IssueTokenPermissionsAsync(subject.UserId);

        // The token: role + group set + break-glass, minus what the boundary removes.
        Assert.Equal(
            new[] { subject.RoleOnly, subject.GroupSetOnly, subject.BreakGlass }.Order(StringComparer.Ordinal),
            tokenPermissions.Order(StringComparer.Ordinal));

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var response = await session.GetWithCookiesAsync($"{IdentityApiRoutes.IdentityWorkbench.EffectiveAccess}/{subject.UserId:D}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        // Backward compatible fields.
        Assert.Equal("iam-effective-access.v1", body.GetProperty("schemaVersion").GetString());
        Assert.Equal(subject.UserId, body.GetProperty("principalId").GetGuid());
        var analyzerPermissions = body.GetProperty("permissions").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(tokenPermissions.Order(StringComparer.Ordinal), analyzerPermissions);

        // The legacy JWT issuer and /me/permissions resolve the same set.
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var legacy = await scope.ServiceProvider.GetRequiredService<IIdentityService>().GetEffectivePermissionsAsync(subject.UserId);
            Assert.Equal(tokenPermissions.Order(StringComparer.Ordinal), legacy.Order(StringComparer.Ordinal));
        }

        // Provenance of each granted permission.
        var grants = body.GetProperty("grants").EnumerateArray()
            .ToDictionary(item => item.GetProperty("code").GetString()!, item => item.GetProperty("sources").EnumerateArray().ToArray());
        var roleSource = Assert.Single(grants[subject.RoleOnly]);
        Assert.Equal("role", roleSource.GetProperty("kind").GetString());
        Assert.Equal(subject.RoleName, roleSource.GetProperty("name").GetString());
        var setSource = Assert.Single(grants[subject.GroupSetOnly]);
        Assert.Equal("permission-set", setSource.GetProperty("kind").GetString());
        Assert.Equal(subject.SetId.ToString("D"), setSource.GetProperty("id").GetString());
        Assert.Equal(subject.GroupId.ToString("D"), setSource.GetProperty("viaGroupId").GetString());
        Assert.Equal("Analyzer group", setSource.GetProperty("viaGroupName").GetString());
        var breakGlassSource = Assert.Single(grants[subject.BreakGlass]);
        Assert.Equal("break-glass", breakGlassSource.GetProperty("kind").GetString());
        Assert.Equal(subject.BreakGlassId.ToString("D"), breakGlassSource.GetProperty("id").GetString());

        // Granted by both the role and the group set, then removed by the boundary.
        var removed = body.GetProperty("removed").EnumerateArray()
            .ToDictionary(item => item.GetProperty("code").GetString()!);
        var boundaryRemoved = removed[subject.RemovedByBoundary];
        Assert.Equal("boundary", boundaryRemoved.GetProperty("removedBy").GetProperty("reason").GetString());
        Assert.Equal(subject.BoundaryId.ToString("D"), boundaryRemoved.GetProperty("removedBy").GetProperty("boundaryId").GetString());
        Assert.Equal(new[] { "permission-set", "role" },
            boundaryRemoved.GetProperty("sources").EnumerateArray().Select(item => item.GetProperty("kind").GetString()).Order());
        Assert.Equal("catalog", removed[subject.NotInCatalog].GetProperty("removedBy").GetProperty("reason").GetString());
        Assert.Contains(subject.BoundaryId,
            body.GetProperty("boundaryIds").EnumerateArray().Select(item => item.GetGuid()));

        // The simulator allows exactly the token permissions.
        foreach (var code in new[] { subject.RoleOnly, subject.GroupSetOnly, subject.BreakGlass, subject.RemovedByBoundary, subject.NotGranted })
        {
            var simulation = await session.PostWithCookiesAsync(IdentityApiRoutes.IdentityWorkbench.PolicySimulator,
                new { userId = subject.UserId, permissionCode = code });
            Assert.Equal(HttpStatusCode.OK, simulation.StatusCode);
            var result = await simulation.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(tokenPermissions.Contains(code, StringComparer.OrdinalIgnoreCase), result.GetProperty("allowed").GetBoolean());
        }
        var removedSimulation = await (await session.PostWithCookiesAsync(IdentityApiRoutes.IdentityWorkbench.PolicySimulator,
            new { userId = subject.UserId, permissionCode = subject.RemovedByBoundary })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("removed", removedSimulation.GetProperty("decision").GetString());
        Assert.Equal(subject.BoundaryId.ToString("D"),
            removedSimulation.GetProperty("removedBy")[0].GetProperty("boundaryId").GetString());
        var notGrantedSimulation = await (await session.PostWithCookiesAsync(IdentityApiRoutes.IdentityWorkbench.PolicySimulator,
            new { userId = subject.UserId, permissionCode = subject.NotGranted })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not-granted", notGrantedSimulation.GetProperty("decision").GetString());
    }

    /// <summary>Runs the real OpenIddict claim population for a password grant of the user.</summary>
    private async Task<string[]> IssueTokenPermissionsAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var handler = ActivatorUtilities.CreateInstance<CustomPopulateTokenClaims>(scope.ServiceProvider);
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(OpenIddictConstants.Claims.Subject, userId.ToString("D")));
        var context = new OpenIddictServerEvents.HandleTokenRequestContext(new OpenIddictServerTransaction
        {
            Request = new OpenIddictRequest { GrantType = OpenIddictConstants.GrantTypes.Password }
        })
        {
            Principal = new ClaimsPrincipal(identity)
        };

        await handler.HandleAsync(context);

        return identity.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions)?.Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
    }

    private async Task<SeededSubject> SeedSubjectAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();

        // Catalog permissions that are not control-plane ones, so no other filter applies.
        var catalog = (await db.Permissions.AsNoTracking().Select(item => item.Code).ToListAsync())
            .Where(code => HisHopePermissions.IsValid(code) && !PrivilegedIdentityPermissionBoundary.IsControlPlanePermission(code))
            .Order(StringComparer.Ordinal)
            .Take(5)
            .ToArray();
        Assert.Equal(5, catalog.Length);
        var (roleOnly, shared, groupSetOnly, breakGlassCode, notGranted) = (catalog[0], catalog[1], catalog[2], catalog[3], catalog[4]);
        const string notInCatalog = "unregistered-service.read";

        var email = $"analyzer-{Guid.NewGuid():N}@test.test";
        var user = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Analyzer", LastName = "Subject" };
        Assert.True((await userManager.CreateAsync(user, "Analyzer!12345")).Succeeded);

        var roleName = $"analyzer-role-{Guid.NewGuid():N}";
        Assert.True((await roleManager.CreateAsync(new Role { Name = roleName })).Succeeded);
        var role = await roleManager.FindByNameAsync(roleName);
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = role!.Id, PermissionCode = roleOnly },
            new RolePermission { RoleId = role.Id, PermissionCode = shared });
        await db.SaveChangesAsync();
        Assert.True((await userManager.AddToRoleAsync(user, roleName)).Succeeded);

        var iamScope = new IamScope { Key = $"analyzer-scope-{Guid.NewGuid():N}", DisplayName = "Analyzer scope" };
        var group = new IamGroup { Key = $"analyzer-group-{Guid.NewGuid():N}", DisplayName = "Analyzer group", ScopeId = iamScope.Id };
        var set = new IamPermissionSet
        {
            Key = $"analyzer-set-{Guid.NewGuid():N}",
            DisplayName = "Analyzer set",
            ScopeId = iamScope.Id,
            LifecycleStatus = AuthorizationConstants.LifecycleStatuses.Published,
            PermissionsJson = JsonSerializer.Serialize(new[] { shared, groupSetOnly, notInCatalog })
        };
        var boundary = new IamPermissionBoundary
        {
            PrincipalId = user.Id,
            PrincipalType = AuthorizationConstants.PrincipalTypes.Human,
            ScopeId = iamScope.Id,
            // Everything except the permission shared by the role and the set.
            AllowedPermissionsJson = JsonSerializer.Serialize(new[] { roleOnly, groupSetOnly, breakGlassCode, notGranted, notInCatalog })
        };
        var breakGlass = new BreakGlassRequest
        {
            Id = Guid.NewGuid(),
            SubjectUserId = user.Id,
            PermissionCode = breakGlassCode,
            FacilityId = "facility-a",
            Reason = "Analyzer provenance test",
            Status = "approved",
            RequestedBy = Guid.NewGuid().ToString("D"),
            ApprovedBy = Guid.NewGuid().ToString("D"),
            ApprovedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        };
        db.IamScopes.Add(iamScope);
        db.IamGroups.Add(group);
        db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = user.Id });
        db.IamPermissionSets.Add(set);
        db.IamPermissionSetAssignments.Add(new IamPermissionSetAssignment
        {
            PermissionSetId = set.Id,
            PrincipalId = group.Id,
            PrincipalType = AuthorizationConstants.PrincipalTypes.Group,
            ScopeId = iamScope.Id,
            Status = AuthorizationConstants.LifecycleStatuses.Active,
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        });
        db.IamPermissionBoundaries.Add(boundary);
        db.BreakGlassRequests.Add(breakGlass);
        await db.SaveChangesAsync();

        return new SeededSubject(user.Id, roleName, set.Id, group.Id, breakGlass.Id, boundary.Id,
            roleOnly, groupSetOnly, breakGlassCode, shared, notInCatalog, notGranted);
    }

    private sealed record SeededSubject(
        Guid UserId,
        string RoleName,
        Guid SetId,
        Guid GroupId,
        Guid BreakGlassId,
        Guid BoundaryId,
        string RoleOnly,
        string GroupSetOnly,
        string BreakGlass,
        string RemovedByBoundary,
        string NotInCatalog,
        string NotGranted);
}
