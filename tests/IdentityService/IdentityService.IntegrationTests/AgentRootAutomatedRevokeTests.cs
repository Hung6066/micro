using System.Net;
using System.Security.Claims;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.InfraAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

[Collection("IdentityServiceIntegration")]
public sealed class AgentRootAutomatedRevokeTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Revoke_endpoints_reject_anonymous_callers()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.GetAsync(IdentityApiRoutes.OpenShipAgentRootActiveGrants)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.PostAsync(IdentityApiRoutes.OpenShipAgentRootRevokeGrants, content: null)).StatusCode);
    }

    [Fact]
    public async Task Revoke_for_one_device_leaves_other_grants_and_returns_live_serials_only()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<AgentRootOptions>>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var now = DateTime.UtcNow;

        var deviceA = Guid.NewGuid();
        var deviceB = Guid.NewGuid();
        var grantA = NewIssuedGrant(now);
        var grantB = NewIssuedGrant(now);
        db.AgentRootGrants.AddRange(grantA, grantB);
        db.AgentRootCertificates.AddRange(
            NewCertificate(grantA.Id, deviceA, "device-a", "1001", now.AddHours(1)),
            // Already past its validity: nothing to put in a KRL.
            NewCertificate(grantA.Id, deviceB, "device-b", "1002", now.AddMinutes(-5)),
            NewCertificate(grantB.Id, deviceB, "device-b", "2001", now.AddHours(1)));
        await db.SaveChangesAsync();

        var http = WorkloadContext();
        var missingReason = await AgentRootGrantEndpoints.RevokeForWorkload(
            new AgentRootGrantEndpoints.AgentRootAutomatedRevokeRequest(" ", deviceA, null), http, db, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(missingReason).StatusCode);

        var result = await AgentRootGrantEndpoints.RevokeForWorkload(
            new AgentRootGrantEndpoints.AgentRootAutomatedRevokeRequest("automated: FalcoCritical on k3s-2", deviceA, null),
            http, db, options, clock, CancellationToken.None);
        var body = Assert.IsType<Ok<AgentRootGrantEndpoints.AgentRootAutomatedRevokeResponse>>(result).Value!;

        Assert.Contains(body.Grants, grant => grant.Id == grantA.Id);
        Assert.DoesNotContain(body.Grants, grant => grant.Id == grantB.Id);
        Assert.Contains("1001", body.Serials);
        Assert.DoesNotContain("1002", body.Serials);
        Assert.DoesNotContain("2001", body.Serials);

        Assert.Equal(AgentRootGrant.StatusRevoked,
            await db.AgentRootGrants.AsNoTracking().Where(item => item.Id == grantA.Id).Select(item => item.Status).SingleAsync());
        Assert.Equal(AgentRootGrant.StatusIssued,
            await db.AgentRootGrants.AsNoTracking().Where(item => item.Id == grantB.Id).Select(item => item.Status).SingleAsync());
        Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_AGENT_ROOT_GRANT_AUTO_REVOKE" && item.ResourceId == grantA.Id.ToString("D")));
        Assert.True(await db.SecuritySignalOutbox.AsNoTracking().AnyAsync(item =>
            item.EventType == AgentRootGrantEndpoints.GrantsRevokedSignal && item.PayloadJson.Contains("1001")));

        // The remaining grant is listed with its serial, then a full revoke takes it too.
        var listed = Assert.IsType<Ok<AgentRootGrantEndpoints.AgentRootActiveGrantsResponse>>(
            await AgentRootGrantEndpoints.ListActiveForWorkload(http, db, options, clock, CancellationToken.None)).Value!;
        Assert.Contains(listed.Grants, grant => grant.Id == grantB.Id && grant.Certificates.Any(item => item.Serial == "2001"));
        Assert.DoesNotContain(listed.Grants, grant => grant.Id == grantA.Id);

        var all = Assert.IsType<Ok<AgentRootGrantEndpoints.AgentRootAutomatedRevokeResponse>>(
            await AgentRootGrantEndpoints.RevokeForWorkload(
                new AgentRootGrantEndpoints.AgentRootAutomatedRevokeRequest("automated: HostIntegrityDrift on pg-53", null, null),
                http, db, options, clock, CancellationToken.None)).Value!;
        Assert.Contains("2001", all.Serials);
        Assert.Contains(all.Grants, grant => grant.Id == grantB.Id);
    }

    private static AgentRootGrant NewIssuedGrant(DateTime now) => new()
    {
        Id = Guid.NewGuid(), AgentId = "openship-agent-root", Reason = "automated revoke test", DurationMinutes = 60,
        Status = AgentRootGrant.StatusIssued, RequestedBy = Guid.NewGuid(), RequestedByEmail = "requester@test.test",
        RequestedAt = now.AddMinutes(-10), ApprovedBy = Guid.NewGuid(), ApprovedByEmail = "approver@test.test",
        ApprovedAt = now.AddMinutes(-9), ValidBefore = now.AddHours(1)
    };

    private static AgentRootCertificate NewCertificate(Guid grantId, Guid deviceId, string deviceName, string serial, DateTime validBefore) => new()
    {
        Id = Guid.NewGuid(), GrantId = grantId, DeviceId = deviceId, DeviceName = deviceName,
        Certificate = "ssh-ed25519-cert-v01@openssh.com AAAA-test", Serial = serial, ValidBefore = validBefore,
        IssuedAt = DateTime.UtcNow.AddMinutes(-9)
    };

    private static DefaultHttpContext WorkloadContext()
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "openship-platform"),
            new Claim("client_id", "openship-platform"),
            new Claim("principal_type", "workload"),
            new Claim("scope", IdentityApiRoutes.OpenShipAgentRootRevokeScope)
        ], "test"));
        return http;
    }
}
