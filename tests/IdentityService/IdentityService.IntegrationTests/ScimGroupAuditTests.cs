using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.DTOs;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>SCIM group create/delete and provisioning group membership are audited with before/after state.</summary>
[Collection("IdentityServiceIntegration")]
public sealed class ScimGroupAuditTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Group_create_and_delete_are_audited_with_member_counts_and_ids()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var roleName = $"SCIM-AUDIT-{Guid.NewGuid():N}";

        var created = await InvokeAsync("CreateGroup", new ScimGroupRequest { DisplayName = roleName }, roleManager, db, ScimContext(), CancellationToken.None);
        var value = created.GetType().GetProperty("Value")!.GetValue(created)!;
        var roleId = (string)value.GetType().GetProperty("Id")!.GetValue(value)!;

        var createAudit = await SingleAuditAsync(db, "SCIM_GROUP_CREATE", roleId);
        Assert.Equal("Group", createAudit.ResourceType);
        Assert.Equal("scim", createAudit.Source);
        Assert.Equal("success", createAudit.Outcome);
        Assert.Equal("scim-client", createAudit.UserId);
        Assert.Null(createAudit.BeforeJson);
        using (var after = JsonDocument.Parse(createAudit.AfterJson!))
        {
            Assert.Equal(roleName, after.RootElement.GetProperty("displayName").GetString());
            Assert.Equal(0, after.RootElement.GetProperty("memberCount").GetInt32());
        }

        var member = new User
        {
            UserName = $"scim-member-{Guid.NewGuid():N}",
            Email = $"scim-member-{Guid.NewGuid():N}@example.test",
            FirstName = "Scim",
            LastName = "Member"
        };
        Assert.True((await userManager.CreateAsync(member)).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(member, roleName)).Succeeded);

        await InvokeAsync("DeleteGroup", roleId, roleManager, db, ScimContext(), CancellationToken.None);

        var deleteAudit = await SingleAuditAsync(db, "SCIM_GROUP_DELETE", roleId);
        Assert.Null(deleteAudit.AfterJson);
        using var before = JsonDocument.Parse(deleteAudit.BeforeJson!);
        Assert.Equal(1, before.RootElement.GetProperty("memberCount").GetInt32());
        Assert.Equal(member.Id.ToString(), Assert.Single(before.RootElement.GetProperty("memberIds").EnumerateArray()).GetString());
        Assert.False(before.RootElement.GetProperty("memberIdsTruncated").GetBoolean());
    }

    [Fact]
    public async Task Provisioned_group_membership_is_audited_and_refused_admin_groups_are_listed()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var roleName = $"SCIM-MEMBER-{Guid.NewGuid():N}";
        Assert.True((await roleManager.CreateAsync(new Role { Name = roleName, Description = "SCIM test", CreatedAt = DateTime.UtcNow })).Succeeded);
        var username = $"scim-groups-{Guid.NewGuid():N}";

        await InvokeAsync("CreateUser", new ScimUserRequest
        {
            UserName = username,
            Name = new ScimName { GivenName = "SCIM", FamilyName = "Groups" },
            Emails = [new ScimEmail { Value = $"{username}@example.test", Primary = true }],
            Roles = [new ScimRole { Value = roleName }, new ScimRole { Value = "Admin" }]
        }, userManager, db, ScimContext(), configuration, CancellationToken.None);

        var user = await userManager.FindByNameAsync(username);
        Assert.NotNull(user);
        var audit = await SingleAuditAsync(db, "SCIM_GROUP_MEMBERS_ADD", user!.Id.ToString());
        using var after = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(new[] { roleName }, after.RootElement.GetProperty("memberOf").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(new[] { "Admin" }, after.RootElement.GetProperty("refusedAdministrative").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("success", audit.Outcome);
        Assert.DoesNotContain("password", audit.AfterJson!, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<AuditLog> SingleAuditAsync(IdentityDbContext db, string action, string resourceId) =>
        await db.AuditLogs.AsNoTracking().SingleAsync(entry => entry.Action == action && entry.ResourceId == resourceId);

    private static HttpContext ScimContext() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("scope", "scim.read scim.write"), new Claim("client_id", "scim-client")], "Bearer"))
    };

    private static async Task<object> InvokeAsync(string methodName, params object?[] args)
    {
        var method = typeof(ScimEndpoints).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(ScimEndpoints).FullName, methodName);
        var task = (Task)(method.Invoke(null, args) ?? throw new InvalidOperationException("SCIM handler returned null."));
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return result.GetType().GetProperty("Result")?.GetValue(result) ?? result;
    }
}
