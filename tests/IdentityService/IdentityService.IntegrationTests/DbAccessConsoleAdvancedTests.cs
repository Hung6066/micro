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
    public async Task Section_18_calls_are_validated_and_forwarded_with_a_session_token()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var (db, options, clock, tokens) = Services(scope);
        var gateway = new RecordingGateway();
        var http = AdminContext(scope);
        var read = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        var write = await SeedActiveGrantAsync(IdentityTestData.AdminId, "write");
        var key = new Dictionary<string, JsonElement> { ["id"] = JsonDocument.Parse("7").RootElement };
        var values = new Dictionary<string, JsonElement> { ["name"] = JsonDocument.Parse("\"x\"").RootElement };

        Assert.Equal(StatusCodes.Status200OK, Status(await DbAccessConsoleEndpoints.Stats(read, "s1", "mean", 20, http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status200OK, Status(await DbAccessConsoleEndpoints.Objects(read, "s1", "policy", http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status200OK, Status(await DbAccessConsoleEndpoints.IndexAdvisor(read, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT * FROM t WHERE a = 1", null, null, 300), http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status200OK, Status(await DbAccessConsoleEndpoints.Normalize(read, "s1",
            new DbAccessConsoleEndpoints.ExportRequest("SELECT 1"), http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status200OK, Status(await DbAccessConsoleEndpoints.Rows(write, "s1",
            new DbAccessConsoleEndpoints.RowsRequest("app", "t", "update", key, values), http, db, tokens, gateway, options, clock, CancellationToken.None)));

        Assert.Equal(["GET /v1/sessions/s1/stats?order=mean&limit=20", "GET /v1/sessions/s1/objects?type=policy", "POST /v1/sessions/s1/index-advisor",
                "POST /v1/sessions/s1/normalize", "POST /v1/sessions/s1/rows"],
            gateway.Requests.Select(item => $"{item.Method} {item.PathAndQuery}"));
        Assert.All(gateway.Requests, item => Assert.False(string.IsNullOrEmpty(item.Token)));
        Assert.DoesNotContain("offset", gateway.Requests[2].Body);
        using (var body = JsonDocument.Parse(gateway.Requests[4].Body!))
        {
            Assert.Equal(7, body.RootElement.GetProperty("key").GetProperty("id").GetInt32());
            Assert.Equal("x", body.RootElement.GetProperty("values").GetProperty("name").GetString());
        }

        // Refused before the gateway: bad order/limit/type, wrong op shapes, row edits on a read grant.
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.Stats(read, "s1", "rows", null, http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.Stats(read, "s1", null, 101, http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.Objects(read, "s1", "table", http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.Rows(write, "s1",
            new DbAccessConsoleEndpoints.RowsRequest("app", "t", "delete", key, values), http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.Rows(write, "s1",
            new DbAccessConsoleEndpoints.RowsRequest("app", "t", "insert", key, values), http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status409Conflict, Status(await DbAccessConsoleEndpoints.Rows(read, "s1",
            new DbAccessConsoleEndpoints.RowsRequest("app", "t", "insert", null, values), http, db, tokens, gateway, options, clock, CancellationToken.None)));
        Assert.Equal(5, gateway.Requests.Count);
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
        Assert.Equal("application/problem+json", content.ContentType);
        // Every gateway field reaches the console; type + errorCode make it a complete problem, so the shared
        // ErrorContractMiddleware keeps it instead of rewriting it to a bare "The request failed.".
        using var body = JsonDocument.Parse(content.ResponseContent!);
        var root = body.RootElement;
        Assert.Equal("statement_error", root.GetProperty("error").GetString());
        Assert.Equal("statement_error", root.GetProperty("errorCode").GetString());
        Assert.Equal("https://his-hope.com/errors/statement_error", root.GetProperty("type").GetString());
        Assert.Equal("column \"nme\" does not exist", root.GetProperty("message").GetString());
        Assert.Equal("column \"nme\" does not exist", root.GetProperty("title").GetString());
        Assert.Equal("42703", root.GetProperty("sqlstate").GetString());
        Assert.Equal(8, root.GetProperty("position").GetInt32());
        Assert.Equal("Perhaps you meant \"name\".", root.GetProperty("hint").GetString());
        Assert.Equal(422, root.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("""{"columns":[],"rows":[]}""", 200)]
    [InlineData("not json", 502)]
    [InlineData("""{"message":"no code"}""", 500)]
    public void Gateway_bodies_without_an_error_code_pass_through(string text, int status)
    {
        var content = Assert.IsType<ContentHttpResult>(DbAccessConsoleEndpoints.GatewayBody(text, status));
        Assert.Equal(text, content.ResponseContent);
        Assert.Equal("application/json", content.ContentType);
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

    [Fact]
    public async Task Team_snippet_reaches_only_people_with_an_active_grant_and_needs_a_grant_to_share()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var db = $"itest_{Guid.NewGuid():N}"[..20];
        var created = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "By email", sql = "SELECT * FROM t WHERE email = 'a@b.c'" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        // Design 18.1: sharing with the team needs an active grant on the snippet's database.
        var refused = await session.PostWithCookiesAsync($"{Root}/saved-queries/{id}/visibility", new { visibility = "team" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        await SeedGrantOnAsync(context, IdentityTestData.AdminId, db);
        var shared = await session.PostWithCookiesAsync($"{Root}/saved-queries/{id}/visibility", new { visibility = "team" });
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        var sharedBody = await shared.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(sharedBody.GetProperty("shared").GetBoolean());
        Assert.Equal("team", sharedBody.GetProperty("visibility").GetString());
        Assert.True(await context.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_DB_ACCESS_SAVED_QUERY_SHARE" && item.ResourceId == id.ToString("D") &&
            (item.Details == null || !item.Details.Contains("a@b.c"))));

        // A reader without an active grant on this database does not see it; with one, read-only.
        var reader = Guid.NewGuid();
        var noGrant = Assert.IsType<Ok<DbAccessSavedQueryEndpoints.SavedQueryDto[]>>(
            await DbAccessSavedQueryEndpoints.List(db, Principal(reader), context, CancellationToken.None)).Value!;
        Assert.Empty(noGrant);
        await SeedGrantOnAsync(context, reader, db);
        var visible = Assert.Single(Assert.IsType<Ok<DbAccessSavedQueryEndpoints.SavedQueryDto[]>>(
            await DbAccessSavedQueryEndpoints.List(null, Principal(reader), context, CancellationToken.None)).Value!);
        Assert.False(visible.Mine);
        Assert.Equal(IdentityTestData.AdminEmail, visible.OwnerEmail, ignoreCase: true);
        Assert.Equal(StatusCodes.Status404NotFound, Status(await DbAccessSavedQueryEndpoints.Update(id,
            new DbAccessSavedQueryEndpoints.SavedQueryRequest(db, "hijack", "SELECT 1"), Principal(reader), context, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status404NotFound, Status(await DbAccessSavedQueryEndpoints.Share(id,
            new DbAccessSavedQueryEndpoints.ShareRequest(false), Principal(reader), context, clock, CancellationToken.None)));

        // The reader can favorite the team snippet; the favorite is theirs only.
        Assert.Equal(StatusCodes.Status204NoContent, Status(await DbAccessSavedQueryEndpoints.SetFavoriteAsync(id, true, Principal(reader), context, clock, CancellationToken.None)));
        Assert.True(Assert.Single(Assert.IsType<Ok<DbAccessSavedQueryEndpoints.SavedQueryDto[]>>(
            await DbAccessSavedQueryEndpoints.List(db, Principal(reader), context, CancellationToken.None)).Value!).Favorite);
        var ownerView = await (await session.GetWithCookiesAsync($"{Root}/saved-queries?db={db}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(Assert.Single(ownerView.EnumerateArray()).GetProperty("favorite").GetBoolean());

        // The old {shared} call still works; making it private hides it again.
        Assert.Equal(HttpStatusCode.OK, (await session.PostWithCookiesAsync($"{Root}/saved-queries/{id}/share", new { shared = false })).StatusCode);
        Assert.Empty(Assert.IsType<Ok<DbAccessSavedQueryEndpoints.SavedQueryDto[]>>(
            await DbAccessSavedQueryEndpoints.List(db, Principal(reader), context, CancellationToken.None)).Value!);
    }

    [Fact]
    public async Task Console_refusals_have_their_own_error_codes()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var (db, options, clock, tokens) = Services(scope);
        var gateway = new RecordingGateway();

        // A grant ending within the margin gets no new token: a clear "ending" error, not a step-up one.
        var ending = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        await db.DbAccessGrants.Where(item => item.Id == ending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ExpiresAt, DateTime.UtcNow.AddSeconds(10)));
        var endingResult = await DbAccessConsoleEndpoints.OpenSession(ending, AdminContext(scope), db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal("db_access_grant_ending", ErrorCode(endingResult));

        // A sign-in without a second factor.
        var active = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        var passwordOnly = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", IdentityTestData.AdminId.ToString("D")),
                new Claim("principal_type", "human"),
                new Claim("amr", "pwd"),
            ], "test")),
        };
        var noMfa = await DbAccessConsoleEndpoints.OpenSession(active, passwordOnly, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal("db_access_mfa_session_required", ErrorCode(noMfa));
        Assert.Empty(gateway.Requests);
    }

    private static string? ErrorCode(IResult result) =>
        Assert.IsType<ProblemHttpResult>(result).ProblemDetails.Extensions.TryGetValue("errorCode", out var code) ? code?.ToString() : null;

    [Fact]
    public async Task Snippets_have_folders_a_64_kb_limit_favorites_and_an_audit_trail_without_the_text()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var db = $"itest_{Guid.NewGuid():N}"[..20];
        var tooBig = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "Big", sql = "SELECT '" + new string('x', 64 * 1024) + "'" });
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        var badFolder = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "F", sql = "SELECT 1", folder = new string('f', 65) });
        Assert.Equal(HttpStatusCode.BadRequest, badFolder.StatusCode);

        var created = await session.PostWithCookiesAsync($"{Root}/saved-queries", new { db, name = "Daily", sql = "SELECT secret_value FROM t", folder = "Reports" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Reports", body.GetProperty("folder").GetString());
        Assert.Equal("private", body.GetProperty("visibility").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await session.PutWithCookiesAsync($"{Root}/saved-queries/{id}/favorite")).StatusCode);
        var listed = await (await session.GetWithCookiesAsync($"{Root}/saved-queries?db={db}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(Assert.Single(listed.EnumerateArray()).GetProperty("favorite").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteWithCookiesAsync($"{Root}/saved-queries/{id}/favorite")).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await session.PutWithCookiesAsync($"{Root}/saved-queries/{id}", new { db, name = "Daily v2", sql = "SELECT 2", folder = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.PostWithCookiesAsync($"{Root}/saved-queries/{id}/visibility", new { visibility = "public" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteWithCookiesAsync($"{Root}/saved-queries/{id}")).StatusCode);

        await using var scope = fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var actions = await context.AuditLogs.AsNoTracking().Where(item => item.ResourceId == id.ToString("D"))
            .Select(item => new { item.Action, item.BeforeJson, item.AfterJson, item.Details }).ToListAsync();
        Assert.Contains(actions, item => item.Action == "AUTHZ_DB_ACCESS_SAVED_QUERY_CREATE");
        Assert.Contains(actions, item => item.Action == "AUTHZ_DB_ACCESS_SAVED_QUERY_UPDATE");
        Assert.Contains(actions, item => item.Action == "AUTHZ_DB_ACCESS_SAVED_QUERY_DELETE");
        Assert.All(actions, item => Assert.DoesNotContain("secret_value", (item.BeforeJson ?? "") + (item.AfterJson ?? "") + (item.Details ?? "")));
        Assert.False(await context.DbAccessSnippetFavorites.AnyAsync(item => item.SavedQueryId == id));
    }

    [Fact]
    public async Task Chart_png_export_needs_the_export_flag_and_is_audited_without_values()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var (db, _, clock, _) = Services(scope);
        var options = new StaticOptions(new DbAccessOptions { ExportEnabled = true });
        var request = new DbAccessConsoleEndpoints.ChartExportRequest("bar", ["status", "count"], 12, new string('c', 64));

        var noExport = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        Assert.Equal(StatusCodes.Status403Forbidden, Status(await DbAccessConsoleEndpoints.RecordChartExport(
            noExport, request, AdminContext(scope), db, options, clock, CancellationToken.None)));

        var withExport = await SeedActiveGrantAsync(IdentityTestData.AdminId, "read");
        await db.DbAccessGrants.Where(item => item.Id == withExport).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Export, true));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await DbAccessConsoleEndpoints.RecordChartExport(
            withExport, request with { ChartType = "radar" }, AdminContext(scope), db, options, clock, CancellationToken.None)));
        Assert.Equal(StatusCodes.Status204NoContent, Status(await DbAccessConsoleEndpoints.RecordChartExport(
            withExport, request, AdminContext(scope), db, options, clock, CancellationToken.None)));
        Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_DB_ACCESS_CHART_EXPORT" && item.ResourceId == withExport.ToString("D") && item.AfterJson!.Contains("\"RowCount\":12")));

        var disabled = new StaticOptions(new DbAccessOptions { ExportEnabled = false });
        Assert.Equal(StatusCodes.Status403Forbidden, Status(await DbAccessConsoleEndpoints.RecordChartExport(
            withExport, request, AdminContext(scope), db, disabled, clock, CancellationToken.None)));
    }

    private sealed class StaticOptions(DbAccessOptions value) : IOptionsMonitor<DbAccessOptions>
    {
        public DbAccessOptions CurrentValue => value;
        public DbAccessOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DbAccessOptions, string?> listener) => null;
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static async Task RemoveFromSharingGroupsAsync(IdentityDbContext db, Guid userId)
    {
        var groupIds = await db.IamGroups.Where(item => item.Key.StartsWith("openship-db-")).Select(item => item.Id).ToListAsync();
        await db.IamGroupMemberships.Where(item => item.UserId == userId && groupIds.Contains(item.GroupId)).ExecuteDeleteAsync();
    }

    private static async Task AddMemberAsync(IdentityDbContext db, string groupKey, Guid userId)
    {
        var group = await db.IamGroups.FirstOrDefaultAsync(item => item.Key == groupKey);
        if (group is null)
        {
            var scopeId = await db.IamScopes.Select(item => (Guid?)item.Id).FirstOrDefaultAsync();
            if (scopeId is null)
            {
                var created = new IamScope { Key = $"db-access-test-{Guid.NewGuid():N}"[..30], DisplayName = "DB access tests", Kind = "tenant" };
                db.IamScopes.Add(created);
                scopeId = created.Id;
            }
            group = new IamGroup { Key = groupKey, DisplayName = groupKey, ScopeId = scopeId.Value };
            db.IamGroups.Add(group);
            await db.SaveChangesAsync();
        }
        if (!await db.IamGroupMemberships.AnyAsync(item => item.GroupId == group.Id && item.UserId == userId))
        {
            db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = userId });
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedGrantOnAsync(IdentityDbContext db, Guid userId, string dbName)
    {
        var now = DateTime.UtcNow;
        db.DbAccessGrants.Add(new DbAccessGrant
        {
            Id = Guid.NewGuid(), DatabaseId = Guid.NewGuid(), DbName = dbName, DataClass = "internal", Level = "read",
            Reason = "Shared query visibility test", DurationMinutes = 60, ApproverGroupKey = DbAccessPolicy.DefaultApproverGroup,
            Status = DbAccessGrant.StatusActive, RequestedBy = userId, RequestedByEmail = "reader@example.test",
            RequestedAt = now, PendingUntil = now.AddHours(1), ActivatedAt = now, ExpiresAt = now.AddMinutes(60),
        });
        await db.SaveChangesAsync();
    }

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
