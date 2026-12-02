using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Four-eyes execution: an approved authorization change is applied by
/// re-running the action with <c>?changeRequestId=</c>. Only the approver may
/// apply it, only while the approval is unexpired, and only once.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class AuthorizationChangeRequestApplyTests(IdentityServiceTestFixture fixture)
{
    private const string AdminRoles = "/api/v1/admin/roles";
    private const string RoleUpdateFlag = "Identity:RoleGovernance:RequireApprovalForAssignedRoles";

    /// <summary>The independent requester; the integration admin is always the approver.</summary>
    private static readonly string OtherAdministrator = Guid.NewGuid().ToString("D");

    public static TheoryData<string> ChangeTypes() => new()
    {
        "role.update",
        "role.publish",
        "role.rollback",
        "policy.publish",
        "policy.rollback"
    };

    [Theory]
    [MemberData(nameof(ChangeTypes))]
    public async Task Approved_change_is_applied_once_by_its_approver(string changeType)
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var change = await CreatePendingChangeAsync(session, changeType);
        await ApproveAsync(session, change.ChangeRequestId);

        var applied = await session.PostWithCookiesAsync(change.ApplyUrl, new { });
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);

        var stored = await FindAsync(change.ChangeRequestId);
        Assert.Equal("executed", stored.Status);
        Assert.NotNull(stored.ExecutedAt);

        var listed = await session.GetWithCookiesAsync(IdentityApiRoutes.AdminAuthorizationChangeRequests);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var row = (await listed.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == change.ChangeRequestId);
        Assert.Equal("executed", row.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, row.GetProperty("executedAt").ValueKind);

        var second = await session.PostWithCookiesAsync(change.ApplyUrl, new { });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("authorization_change_not_approved", await ErrorCodeAsync(second));
    }

    [Theory]
    [MemberData(nameof(ChangeTypes))]
    public async Task Apply_is_refused_for_another_administrator_and_after_expiry(string changeType)
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var change = await CreatePendingChangeAsync(session, changeType);

        // Approved by somebody else: the integration admin is neither the approver
        // nor allowed to execute on the approver's behalf.
        await UpdateAsync(change.ChangeRequestId, item =>
        {
            item.Status = "approved";
            item.ApprovedBy = Guid.NewGuid().ToString("D");
            item.DecidedAt = DateTime.UtcNow;
        });
        var wrongPerson = await session.PostWithCookiesAsync(change.ApplyUrl, new { });
        Assert.Equal(HttpStatusCode.Conflict, wrongPerson.StatusCode);
        Assert.Equal("authorization_change_not_approved", await ErrorCodeAsync(wrongPerson));

        // Approved by this admin, but the approval window has closed.
        await UpdateAsync(change.ChangeRequestId, item =>
        {
            item.ApprovedBy = IdentityTestData.AdminId.ToString("D");
            item.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        });
        var expired = await session.PostWithCookiesAsync(change.ApplyUrl, new { });
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("authorization_change_not_approved", await ErrorCodeAsync(expired));

        var stored = await FindAsync(change.ChangeRequestId);
        Assert.Equal("approved", stored.Status);
        Assert.Null(stored.ExecutedAt);

        // Control: the same request is applicable once both conditions hold, so the
        // refusals above were caused by the approver and the expiry alone.
        await UpdateAsync(change.ChangeRequestId, item => item.ExpiresAt = DateTime.UtcNow.AddHours(1));
        Assert.Equal(HttpStatusCode.OK, (await session.PostWithCookiesAsync(change.ApplyUrl, new { })).StatusCode);
    }

    [Fact]
    public async Task Requester_cannot_approve_their_own_change()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var roleId = await CreateRoleAsync(session);
        var publish = await session.PostWithCookiesAsync($"{AdminRoles}/{roleId:D}/publish", new { });
        Assert.Equal(HttpStatusCode.Accepted, publish.StatusCode);
        var changeRequestId = (await publish.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changeRequestId").GetGuid();

        var approve = await session.PostWithCookiesAsync(
            $"{IdentityApiRoutes.AdminAuthorizationChangeRequests}/{changeRequestId:D}/approve", new { });

        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal("maker_checker_conflict", await ErrorCodeAsync(approve));
    }

    private async Task<PendingChange> CreatePendingChangeAsync(SessionClient session, string changeType)
    {
        Guid resourceId;
        string applyUrl;
        HttpResponseMessage created;
        switch (changeType)
        {
            case "role.update":
                resourceId = await CreateRoleAsync(session);
                await AssignRoleToThrowawayUserAsync(resourceId);
                var configuration = fixture.Services.GetRequiredService<IConfiguration>();
                configuration[RoleUpdateFlag] = "true";
                try
                {
                    created = await session.PutWithCookiesAsync($"{AdminRoles}/{resourceId:D}", new
                    {
                        name = $"integration-apply-updated-{Guid.NewGuid():N}",
                        description = "Approved definition applied by the approver",
                        permissions = Array.Empty<string>(),
                        owner = "identity-service"
                    });
                }
                finally
                {
                    configuration[RoleUpdateFlag] = "false";
                }
                applyUrl = $"{AdminRoles}/{resourceId:D}/apply-update";
                break;
            case "role.publish":
                resourceId = await CreateRoleAsync(session);
                created = await session.PostWithCookiesAsync($"{AdminRoles}/{resourceId:D}/publish", new { });
                applyUrl = $"{AdminRoles}/{resourceId:D}/publish";
                break;
            case "role.rollback":
                resourceId = await CreateRoleAsync(session);
                var update = await session.PutWithCookiesAsync($"{AdminRoles}/{resourceId:D}", new
                {
                    name = $"integration-apply-v2-{Guid.NewGuid():N}",
                    description = "Second template version",
                    permissions = Array.Empty<string>(),
                    owner = "identity-service"
                });
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
                created = await session.PostWithCookiesAsync($"{AdminRoles}/{resourceId:D}/rollback", new { });
                applyUrl = $"{AdminRoles}/{resourceId:D}/rollback";
                break;
            case "policy.publish":
                resourceId = await SeedPolicyAsync(withPreviousVersion: false);
                created = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminPolicy(resourceId)}/publish", new { });
                applyUrl = $"{IdentityApiRoutes.AdminPolicy(resourceId)}/publish";
                break;
            case "policy.rollback":
                resourceId = await SeedPolicyAsync(withPreviousVersion: true);
                created = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminPolicy(resourceId)}/rollback", new { });
                applyUrl = $"{IdentityApiRoutes.AdminPolicy(resourceId)}/rollback";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(changeType), changeType, null);
        }

        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var changeRequestId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changeRequestId").GetGuid();
        var stored = await FindAsync(changeRequestId);
        Assert.Equal(changeType, stored.Action);
        Assert.Equal(resourceId, stored.ResourceId);

        // The request was raised by the integration admin; hand it to an independent
        // requester so the same admin can act as the second (approving) administrator.
        await UpdateAsync(changeRequestId, item => item.RequestedBy = OtherAdministrator);
        return new PendingChange(changeRequestId, $"{applyUrl}?changeRequestId={changeRequestId:D}");
    }

    private static async Task ApproveAsync(SessionClient session, Guid changeRequestId)
    {
        var approve = await session.PostWithCookiesAsync(
            $"{IdentityApiRoutes.AdminAuthorizationChangeRequests}/{changeRequestId:D}/approve", new { });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var body = await approve.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approved", body.GetProperty("status").GetString());
        Assert.Equal(IdentityTestData.AdminId.ToString("D"), body.GetProperty("approvedBy").GetString());
    }

    private static async Task<Guid> CreateRoleAsync(SessionClient session)
    {
        var create = await session.PostWithCookiesAsync(AdminRoles, new
        {
            name = $"integration-apply-role-{Guid.NewGuid():N}",
            description = "Role used to exercise approved change execution",
            permissions = Array.Empty<string>(),
            owner = "identity-service"
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        return (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task AssignRoleToThrowawayUserAsync(Guid roleId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var email = $"apply-holder-{Guid.NewGuid():N}@test.test";
        var holder = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Role", LastName = "Holder" };
        Assert.True((await userManager.CreateAsync(holder, "RoleHolder!12345")).Succeeded);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = holder.Id, RoleId = roleId });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SeedPolicyAsync(bool withPreviousVersion)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var key = $"integration-apply-policy-{Guid.NewGuid():N}";
        if (withPreviousVersion)
        {
            db.AuthorizationPolicies.Add(new AuthorizationPolicyDefinition
            {
                Key = key,
                Description = "Previous published version",
                Owner = "identity-tests",
                Version = 1,
                LifecycleStatus = "retired",
                RulesJson = "{\"requiredFacility\":true}",
                CreatedBy = OtherAdministrator
            });
        }
        var current = new AuthorizationPolicyDefinition
        {
            Key = key,
            Description = "Policy version under four-eyes control",
            Owner = "identity-tests",
            Version = withPreviousVersion ? 2 : 1,
            LifecycleStatus = withPreviousVersion ? "published" : "draft",
            RulesJson = "{\"requiredFacility\":true,\"allowedPurposeOfUse\":[\"treatment\"]}",
            // Policy publish also enforces maker-checker against the draft author.
            CreatedBy = OtherAdministrator
        };
        db.AuthorizationPolicies.Add(current);
        await db.SaveChangesAsync();
        return current.Id;
    }

    private async Task<AuthorizationChangeRequest> FindAsync(Guid id)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return await db.AuthorizationChangeRequests.AsNoTracking().SingleAsync(item => item.Id == id);
    }

    private async Task UpdateAsync(Guid id, Action<AuthorizationChangeRequest> change)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var item = await db.AuthorizationChangeRequests.SingleAsync(value => value.Id == id);
        change(item);
        await db.SaveChangesAsync();
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }

    private sealed record PendingChange(Guid ChangeRequestId, string ApplyUrl);
}
