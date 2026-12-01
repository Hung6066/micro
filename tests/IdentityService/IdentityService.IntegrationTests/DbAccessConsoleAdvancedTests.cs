using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.DbAccess;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>Contract 16.2 forwarding (schema, cancel, explain, offset, error shape) and saved queries (section 17).</summary>
[Collection("IdentityServiceIntegration")]
public sealed class DbAccessConsoleAdvancedTests(IdentityServiceTestFixture fixture)
{
    private static readonly string Root = $"{IdentityApiRoutes.Admin}/db-access";

    [Fact]
    public async Task Schema_cancel_explain_and_offset_are_forwarded_with_a_session_token()
    {
        var grantId = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        await using var scope = fixture.Services.CreateAsyncScope();
        var (db, options, clock, tokens) = Services(scope);
        var gateway = new RecordingGateway();
        var http = AdminContext(scope);

        var schema = await DbAccessConsoleEndpoints.Schema(grantId, "s1", true, http, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Status(schema));
        var cancel = await DbAccessConsoleEndpoints.ForwardAsync(grantId, "s1", "cancel", null, http, db, tokens, gateway, options, clock,
            writeOnly: false, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Status(cancel));
        var explain = await DbAccessConsoleEndpoints.Explain(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT * FROM t", null, null, Offset: 300), http, db, tokens, gateway, options, clock,
            CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Status(explain));
        var more = await DbAccessConsoleEndpoints.Query(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT * FROM t", null, null, Offset: 200), http, db, tokens, gateway, options, clock,
            CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Status(more));

        Assert.Equal(["GET /v1/sessions/s1/schema?refresh=1", "POST /v1/sessions/s1/cancel", "POST /v1/sessions/s1/explain", "POST /v1/sessions/s1/query"],
            gateway.Requests.Select(item => $"{item.Method} {item.PathAndQuery}"));
        Assert.All(gateway.Requests, item => Assert.False(string.IsNullOrEmpty(item.Token)));
        // Offset is never sent with explain; it is with "load more".
        Assert.DoesNotContain("offset", gateway.Requests[2].Body);
        using (var body = JsonDocument.Parse(gateway.Requests[3].Body!))
            Assert.Equal(200, body.RootElement.GetProperty("offset").GetInt32());

        foreach (var bad in new[] { -100, 150, 1000 })
        {
            var refused = await DbAccessConsoleEndpoints.Query(grantId, "s1",
                new DbAccessConsoleEndpoints.QueryRequest("SELECT 1", null, null, bad), http, db, tokens, gateway, options, clock, CancellationToken.None);
            Assert.Equal(StatusCodes.Status400BadRequest, Status(refused));
        }
        var leader = await DbAccessConsoleEndpoints.Explain(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT 1", "leader", null), http, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Status(leader));
        Assert.Equal(4, gateway.Requests.Count);
    }

    [Fact]
    public async Task Statement_error_with_sqlstate_and_position_reaches_the_console_unchanged()
    {
        var grantId = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        await using var scope = fixture.Services.CreateAsyncScope();
        var (db, options, clock, tokens) = Services(scope);
        const string error = """{"error":"statement_error","message":"column \"nme\" does not exist","sqlstate":"42703","position":8,"hint":"Perhaps you meant \"name\"."}""";
        var gateway = new RecordingGateway(HttpStatusCode.UnprocessableEntity, error);

        var result = await DbAccessConsoleEndpoints.Query(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT nme FROM t", null, null), AdminContext(scope), db, tokens, gateway, options, clock,
            CancellationToken.None);
        var content = Assert.IsType<ContentHttpResult>(result);
        Assert.Equal(422, content.StatusCode);
        Assert.Equal(error, content.ResponseContent);
    }

    [Fact]
    public async Task Saved_queries_belong_to_their_owner()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var db = $"itest_{Guid.NewGuid():N}"[..20];
        var created = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "Recent leads", sql = "SELECT * FROM leads LIMIT 100" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var duplicate = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "Recent leads", sql = "SELECT 1" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var invalid = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db = "Bad Name", name = "x", sql = "SELECT 1" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var updated = await session.PutWithCookiesAsync($"{Root}/saved-queries/{id}", new { db, name = "Recent leads", sql = "SELECT id FROM leads" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var list = await (await session.GetWithCookiesAsync($"{Root}/saved-queries?db={db}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SELECT id FROM leads", Assert.Single(list.EnumerateArray()).GetProperty("sql").GetString());

        // Another person neither sees, changes nor deletes it.
        await using var scope = fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var stranger = Principal(Guid.NewGuid());
        var theirs = Assert.IsType<Ok<DbAccessSavedQueryEndpoints.SavedQueryDto[]>>(
            await DbAccessSavedQueryEndpoints.List(db, stranger, context, CancellationToken.None)).Value!;
        Assert.Empty(theirs);
        Assert.Equal(StatusCodes.Status404NotFound, Status(await DbAccessSavedQueryEndpoints.Update(id,
            new DbAccessSavedQueryEndpoints.SavedQueryRequest(db, "mine now", "SELECT 2"), stranger, context, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status404NotFound, Status(await DbAccessSavedQueryEndpoints.Delete(id, stranger, context, CancellationToken.None)));

        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteWithCookiesAsync($"{Root}/saved-queries/{id}")).StatusCode);
    }

    [Fact]
    public async Task Audit_mine_returns_only_the_callers_statements_even_for_super_admins()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var dbName = $"itest_{Guid.NewGuid():N}"[..20];
        db.DbAccessAuditRecords.AddRange(Record(dbName, IdentityTestData.AdminId.ToString("D")), Record(dbName, Guid.NewGuid().ToString("D")));
        await db.SaveChangesAsync();
        using var session = await fixture.CreateAuthenticatedSessionAsync();

        var all = await (await session.GetWithCookiesAsync($"{Root}/audit?db={dbName}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, all.GetArrayLength());
        var mine = await (await session.GetWithCookiesAsync($"{Root}/audit?db={dbName}&mine=true")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(IdentityTestData.AdminId.ToString("D"), Assert.Single(mine.EnumerateArray()).GetProperty("userId").GetString());
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private static (IdentityDbContext, IOptionsMonitor<DbAccessOptions>, TimeProvider, DbAccessSessionTokenIssuer) Services(AsyncServiceScope scope) => (
        scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
        scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
        scope.ServiceProvider.GetRequiredService<TimeProvider>(),
        scope.ServiceProvider.GetRequiredService<DbAccessSessionTokenIssuer>());

    private async Task<Guid> SeedActiveGrantAsync(Guid userId, string level)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTime.UtcNow;
        var grant = new DbAccessGrant
        {
            Id = Guid.NewGuid(), DatabaseId = Guid.NewGuid(), DbName = $"itest_{Guid.NewGuid():N}"[..20], DataClass = "internal", Level = level,
            Reason = "Advanced console test", DurationMinutes = 60, ApproverGroupKey = DbAccessPolicy.DefaultApproverGroup,
            Status = DbAccessGrant.StatusActive, RequestedBy = userId, RequestedByEmail = IdentityTestData.AdminEmail,
            RequestedAt = now, PendingUntil = now.AddHours(1), ActivatedAt = now, ExpiresAt = now.AddMinutes(60),
        };
        db.DbAccessGrants.Add(grant);
        await db.SaveChangesAsync();
        return grant.Id;
    }

    private static DbAccessAuditRecord Record(string db, string userId) => new()
    {
        Id = Guid.NewGuid(), Time = DateTime.UtcNow, ReceivedAt = DateTime.UtcNow, GrantIdRaw = Guid.NewGuid().ToString("D"), UserId = userId,
        Db = db, Level = "read", Source = "replica", StatementSha256 = new string('b', 64), Outcome = "ok", ClientId = "openship-db-access-gateway",
        StatementNormalized = "SELECT $1",
    };

    private static DefaultHttpContext Principal(Guid userId) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId.ToString("D")), new Claim("principal_type", "human")], "test")),
    };

    private static DefaultHttpContext AdminContext(AsyncServiceScope scope) => new()
    {
        RequestServices = scope.ServiceProvider,
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", IdentityTestData.AdminId.ToString("D")),
            new Claim("principal_type", "human"),
            new Claim("amr", "pwd"),
            new Claim("amr", "otp"),
            new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ], "test")),
    };

    private sealed class RecordingGateway(HttpStatusCode status = HttpStatusCode.OK, string body = """{"ok":true}""") : IHttpClientFactory
    {
        public sealed record Sent(string Method, string PathAndQuery, string Token, string? Body);
        public List<Sent> Requests { get; } = [];
        public HttpStatusCode Status { get; } = status;
        public string Body { get; } = body;

        public HttpClient CreateClient(string name) => new(new Handler(this)) { BaseAddress = new Uri("http://db-access-gateway.test/") };

        private sealed class Handler(RecordingGateway owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var content = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                owner.Requests.Add(new Sent(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.Parameter ?? "", content));
                return new HttpResponseMessage(owner.Status) { Content = new StringContent(owner.Body, Encoding.UTF8, "application/json") };
            }
        }
    }
}
