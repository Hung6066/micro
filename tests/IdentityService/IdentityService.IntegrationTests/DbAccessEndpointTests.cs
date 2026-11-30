using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.DbAccess;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Database access (openship docs/security/db-access-design.md, part A): section 4 approvals,
/// the gateway contract of section 16/16.1 and the SQL console BFF.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class DbAccessEndpointTests(IdentityServiceTestFixture fixture)
{
    private static readonly string Root = $"{IdentityApiRoutes.Admin}/db-access";
    private const string IdentityDb = "osdb_deb8aec8c19423482fff1572ce539bd2";

    [Fact]
    public async Task Gateway_api_rejects_anonymous_and_human_callers()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.GetAsync($"{IdentityApiRoutes.DbAccessGateway}/grants/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.PostAsync($"{IdentityApiRoutes.DbAccessGateway}/audit", content: null)).StatusCode);

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var human = await session.GetWithCookiesAsync($"{IdentityApiRoutes.DbAccessGateway}/column-classification?db={IdentityDb}");
        Assert.Equal(HttpStatusCode.Forbidden, human.StatusCode);
    }

    [Fact]
    public async Task Migration_seeds_gateway_client_without_secret_catalog_and_column_labels()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var client = await db.OpenIddictApplications.AsNoTracking().SingleAsync(item => item.ClientId == "openship-db-access-gateway");
        Assert.Null(client.ClientSecret);
        Assert.Equal("confidential", client.ClientType);
        Assert.Contains("scp:openship.db-access.gateway", client.Permissions);
        Assert.Contains("gt:client_credentials", client.Permissions);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM openiddict_scopes WHERE name = {0}", IdentityApiRoutes.DbAccessGatewayScope).SingleAsync());
        Assert.Equal("secret", (await db.DbAccessDatabases.AsNoTracking().SingleAsync(item => item.Name == IdentityDb)).DataClass);

        var rules = Assert.IsType<Ok<List<DbAccessGatewayEndpoints.ColumnRuleResponse>>>(
            await DbAccessGatewayEndpoints.GetColumnClassification(IdentityDb, db, CancellationToken.None)).Value!;
        Assert.Contains(rules, rule => rule is { Schema: "public", Table: "asp_net_users", Column: "password_hash", Label: "secret", Mask: "full" });
        Assert.Contains(rules, rule => rule is { Table: "asp_net_users", Column: "email", Mask: "partial" });
        Assert.All(rules, rule => Assert.Contains(rule.Mask, DbAccessPolicy.Masks));
        var json = JsonSerializer.Serialize(rules[0]);
        foreach (var field in new[] { "\"schema\"", "\"table\"", "\"column\"", "\"label\"", "\"mask\"" })
            Assert.Contains(field, json);

        var invalid = await DbAccessGatewayEndpoints.GetColumnClassification("Bad Name", db, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(invalid).StatusCode);
    }

    [Fact]
    public async Task Reader_gets_self_service_read_on_internal_database_and_revocation_reaches_the_gateway()
    {
        var database = await AddDatabaseAsync("internal");
        await AddMemberAsync(DbAccessPolicy.ReaderGroup, IdentityTestData.AdminId);
        using var session = await fixture.CreateAuthenticatedSessionAsync();

        var created = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 60, reason = "Check order counts after deploy" });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.Created, body);
        var grant = JsonDocument.Parse(body).RootElement;
        Assert.Equal("active", grant.GetProperty("status").GetString());
        Assert.Equal(0, grant.GetProperty("requiredApprovals").GetInt32());
        var id = grant.GetProperty("id").GetGuid();

        var status = await GatewayGrantAsync(id);
        Assert.Equal("active", status.Status);
        Assert.Equal(IdentityTestData.AdminId.ToString("D"), status.UserId);
        Assert.Equal(database.Name, status.Db);
        Assert.Equal("read", status.Level);
        Assert.False(status.Export);
        Assert.True(DateTime.Parse(status.ExpiresAt).ToUniversalTime() > DateTime.UtcNow.AddMinutes(55));

        // One open grant per (person, database).
        var second = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 30, reason = "Second request on the same db" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var revoked = await session.PostWithCookiesAsync($"{Root}/grants/{id}/revoke", new { reason = "Done" });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal("revoked", (await GatewayGrantAsync(id)).Status);
        await AssertAuditAsync("AUTHZ_DB_ACCESS_GRANT_REVOKE", id);
    }

    [Fact]
    public async Task Sensitive_read_needs_another_approver_from_the_approver_group()
    {
        var database = await AddDatabaseAsync("sensitive");
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var created = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 90, reason = "Investigate duplicate leads" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", grant.GetProperty("status").GetString());
        var id = grant.GetProperty("id").GetGuid();
        Assert.Equal(StatusCodes.Status404NotFound, (await GatewayGrantResultAsync(id)).StatusCode);

        // Four-eyes: the requester cannot decide.
        var self = await session.PostWithCookiesAsync($"{Root}/grants/{id}/approve", new { });
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Equal("db_access_self_approval", await ErrorCodeAsync(self));

        var outsider = await CreateUserAsync("outsider");
        Assert.Equal("db_access_not_approver", await DecideAsync(id, outsider, approve: true, ["pwd", "otp"]));

        var approver = await CreateUserAsync("approver");
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, approver.Id);
        // Approvers need MFA within 15 minutes.
        Assert.Equal("step_up_required", await DecideAsync(id, approver, approve: true, ["pwd"]));
        Assert.Equal("step_up_required", await DecideAsync(id, approver, approve: true, ["pwd", "otp"], authAgeMinutes: 20));
        Assert.Null(await DecideAsync(id, approver, approve: true, ["pwd", "otp"]));

        var status = await GatewayGrantAsync(id);
        Assert.Equal("active", status.Status);
        var expires = DateTime.Parse(status.ExpiresAt).ToUniversalTime();
        Assert.InRange(expires, DateTime.UtcNow.AddMinutes(85), DateTime.UtcNow.AddMinutes(91));
        await AssertAuditAsync("AUTHZ_DB_ACCESS_GRANT_ACTIVATE", id);
    }

    [Fact]
    public async Task Sensitive_read_over_two_hours_and_secret_write_without_ticket_are_refused()
    {
        var sensitive = await AddDatabaseAsync("sensitive");
        var secret = await AddDatabaseAsync("secret");
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        session.SetBearerToken(await fixture.CreateFreshMfaAdminTokenAsync(["pwd", "passkey"]));

        var tooLong = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = sensitive.Id, level = "read", durationMinutes = 121, reason = "Investigate duplicate leads" });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var noTicket = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = secret.Id, level = "write", durationMinutes = 30, reason = "Fix one broken account row" });
        Assert.Equal(HttpStatusCode.BadRequest, noTicket.StatusCode);
        Assert.Contains("ticketRef", await noTicket.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Secret_read_needs_passkeys_and_two_distinct_approvers()
    {
        var database = await AddDatabaseAsync("secret");
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var otpOnly = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 60, reason = "Audit MFA enrolment counts" });
        Assert.Equal(HttpStatusCode.Forbidden, otpOnly.StatusCode);
        Assert.Equal("passkey_step_up_required", await ErrorCodeAsync(otpOnly));

        session.SetBearerToken(await fixture.CreateFreshMfaAdminTokenAsync(["pwd", "passkey"]));
        var created = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 60, reason = "Audit MFA enrolment counts" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var first = await CreateUserAsync("approver-a");
        var second = await CreateUserAsync("approver-b");
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, first.Id);
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, second.Id);

        Assert.Equal("passkey_step_up_required", await DecideAsync(id, first, approve: true, ["pwd", "otp"]));
        Assert.Null(await DecideAsync(id, first, approve: true, ["pwd", "passkey"]));
        Assert.Equal(StatusCodes.Status404NotFound, (await GatewayGrantResultAsync(id)).StatusCode); // still pending
        Assert.Equal("db_access_already_decided", await DecideAsync(id, first, approve: true, ["pwd", "passkey"]));
        Assert.Null(await DecideAsync(id, second, approve: true, ["pwd", "webauthn"]));
        Assert.Equal("active", (await GatewayGrantAsync(id)).Status);
    }

    [Fact]
    public async Task Rejection_closes_the_request()
    {
        var database = await AddDatabaseAsync("sensitive");
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var created = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "write", durationMinutes = 30, reason = "Fix a stuck order status" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var approver = await CreateUserAsync("rejecter");
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, approver.Id);

        Assert.Null(await DecideAsync(id, approver, approve: false, ["pwd", "otp"]));
        await using var scope = fixture.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == id);
        Assert.Equal(DbAccessGrant.StatusRejected, stored.Status);
        Assert.Equal(approver.Email, stored.ClosedByEmail);
    }

    [Fact]
    public async Task Audit_post_accepts_the_contract_record_with_source_reason_and_rejects_bad_records()
    {
        var grantId = Guid.NewGuid();
        var json = $$"""
            {"time":"2026-11-30T10:00:00.000Z","grant_id":"{{grantId}}","user_id":"{{IdentityTestData.AdminId}}","email":"admin@hishop.com",
             "db":"{{IdentityDb}}","level":"read","source":"leader","source_reason":"replica lag during incident",
             "statement_fingerprint":"a1b2c3d4e5f60718","statement_normalized":"SELECT id FROM asp_net_users WHERE email = $1",
             "statement_sha256":"{{new string('a', 64)}}","rows_returned":1,"rows_affected":0,"duration_ms":12,
             "outcome":"ok","block_reason":null,"masked":true,"export_sha256":null}
            """;
        var record = JsonSerializer.Deserialize<DbAccessGatewayEndpoints.AuditRecordRequest>(json)!;
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var ok = await DbAccessGatewayEndpoints.PostAudit(record, WorkloadContext(), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status204NoContent, Assert.IsAssignableFrom<IStatusCodeHttpResult>(ok).StatusCode);
        var stored = await db.DbAccessAuditRecords.AsNoTracking().SingleAsync(item => item.GrantId == grantId);
        Assert.Equal("replica lag during incident", stored.SourceReason);
        Assert.Equal("leader", stored.Source);
        Assert.True(stored.Masked);
        Assert.Equal("openship-db-access-gateway", stored.ClientId);

        var bad = record with { Outcome = "maybe", StatementSha256 = "not-a-hash" };
        var refused = await DbAccessGatewayEndpoints.PostAudit(bad, WorkloadContext(), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(refused).StatusCode);
    }

    [Fact]
    public async Task Column_classification_change_applies_only_after_another_admin_approves()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var column = $"col_{Guid.NewGuid():N}"[..20];
        var proposed = await session.PostWithCookiesAsync($"{Root}/column-classification/changes", new
        {
            action = "upsert", db = IdentityDb, schema = "public", table = "asp_net_users", column, label = "secret", mask = "hash",
            reason = "New column holds a recovery secret",
        });
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        var id = (await proposed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var self = await session.PostWithCookiesAsync($"{Root}/column-classification/changes/{id}/approve");
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);

        var approver = await CreateUserAsync("classifier");
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, approver.Id);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.False(await db.DbColumnClassifications.AnyAsync(item => item.ColumnName == column));
        var result = await DbAccessEndpoints.DecideClassificationChangeAsync(id, approve: true,
            HumanContext(scope, approver, ["pwd", "otp"]), db,
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(), CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var rules = Assert.IsType<Ok<List<DbAccessGatewayEndpoints.ColumnRuleResponse>>>(
            await DbAccessGatewayEndpoints.GetColumnClassification(IdentityDb, db, CancellationToken.None)).Value!;
        Assert.Contains(rules, rule => rule.Column == column && rule.Mask == "hash");
    }

    [Fact]
    public async Task Console_bff_forwards_with_a_fresh_session_token_and_enforces_leader_reason()
    {
        var database = await AddDatabaseAsync("internal");
        await AddMemberAsync(DbAccessPolicy.ReaderGroup, IdentityTestData.AdminId);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var created = await session.PostWithCookiesAsync($"{Root}/grants",
            new { databaseId = database.Id, level = "read", durationMinutes = 10, reason = "Console forwarding test" });
        var grantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var tokens = scope.ServiceProvider.GetRequiredService<DbAccessSessionTokenIssuer>();
        var gateway = new RecordingGateway();
        var admin = new TestUser(IdentityTestData.AdminId, IdentityTestData.AdminEmail);
        var http = HumanContext(scope, admin, ["pwd", "otp"]);

        var noReason = await DbAccessConsoleEndpoints.Query(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT 1", "leader", null), http, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(noReason).StatusCode);
        Assert.Empty(gateway.Requests);

        var ok = await DbAccessConsoleEndpoints.Query(grantId, "s1",
            new DbAccessConsoleEndpoints.QueryRequest("SELECT 1", "leader", "replica lag"), http, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(ok).StatusCode);
        var sent = Assert.Single(gateway.Requests);
        Assert.Equal("/v1/sessions/s1/query", sent.Path);
        using (var body = JsonDocument.Parse(sent.Body!))
        {
            Assert.Equal("SELECT 1", body.RootElement.GetProperty("sql").GetString());
            Assert.Equal("leader", body.RootElement.GetProperty("source").GetString());
            Assert.Equal("replica lag", body.RootElement.GetProperty("reason").GetString());
        }

        // The session token: signed with the key published at /.well-known/jwks, contract claims, <= 15 min.
        var keys = (await scope.ServiceProvider.GetRequiredService<IVaultKeyProvider>().GetJwksAsync()).ToList();
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(sent.Token, new TokenValidationParameters
        {
            ValidAudience = "db-access", ValidateIssuer = false, IssuerSigningKeys = keys, ValidateLifetime = true,
        });
        Assert.True(validation.IsValid, validation.Exception?.Message);
        var jwt = new JsonWebToken(sent.Token);
        Assert.Equal(grantId.ToString("D"), jwt.GetClaim("grant_id").Value);
        Assert.Equal(database.Name, jwt.GetClaim("db").Value);
        Assert.Equal("read", jwt.GetClaim("level").Value);
        Assert.Equal(IdentityTestData.AdminId.ToString("D"), jwt.Subject);
        Assert.Contains(jwt.Claims, claim => claim.Type == "amr" && claim.Value == "otp");
        Assert.True(jwt.TryGetPayloadValue<bool>("export", out var export) && !export);
        Assert.True(jwt.ValidTo <= DateTime.UtcNow.AddMinutes(15).AddSeconds(5));

        // Someone else's grant looks missing; a revoked grant gets no token.
        var stranger = await CreateUserAsync("stranger");
        var foreign = await DbAccessConsoleEndpoints.OpenSession(grantId, HumanContext(scope, stranger, ["pwd", "otp"]), db, tokens, gateway,
            options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsAssignableFrom<IStatusCodeHttpResult>(foreign).StatusCode);
        await session.PostWithCookiesAsync($"{Root}/grants/{grantId}/revoke", new { reason = "done" });
        var closed = await DbAccessConsoleEndpoints.OpenSession(grantId, http, db, tokens, gateway, options, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeHttpResult>(closed).StatusCode);
        Assert.Single(gateway.Requests);
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private sealed record TestUser(Guid Id, string Email);

    private async Task<TestUser> CreateUserAsync(string prefix)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var email = $"db-{prefix}-{Guid.NewGuid():N}@example.test";
        var user = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Db", LastName = prefix };
        Assert.True((await userManager.CreateAsync(user, "DbAccess!12345")).Succeeded);
        return new TestUser(user.Id, email);
    }

    private async Task AddMemberAsync(string groupKey, Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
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

    private async Task<DbAccessDatabase> AddDatabaseAsync(string dataClass)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var item = new DbAccessDatabase
        {
            Id = Guid.NewGuid(), Name = $"itest_{Guid.NewGuid():N}"[..20], DisplayName = $"Test {dataClass}", DataClass = dataClass,
            IsActive = true, AddedAt = DateTime.UtcNow, AddedByEmail = "tests@example.test",
        };
        db.DbAccessDatabases.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    /// <summary>Calls the decision handler as another person (null = success, otherwise the errorCode).</summary>
    private async Task<string?> DecideAsync(Guid grantId, TestUser user, bool approve, string[] amr, int authAgeMinutes = 1)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var result = await DbAccessEndpoints.DecideAsync(grantId, approve ? DbAccessApproval.DecisionApprove : DbAccessApproval.DecisionReject,
            new DbAccessEndpoints.DecisionRequest(null), HumanContext(scope, user, amr, authAgeMinutes),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>(), CancellationToken.None);
        return await ErrorCodeAsync(result);
    }

    private static DefaultHttpContext HumanContext(AsyncServiceScope scope, TestUser user, string[] amr, int authAgeMinutes = 1)
    {
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString("D")),
            new("email", user.Email),
            new("principal_type", "human"),
            new("auth_time", DateTimeOffset.UtcNow.AddMinutes(-authAgeMinutes).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        claims.AddRange(amr.Select(value => new Claim("amr", value)));
        return new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
        };
    }

    private static DefaultHttpContext WorkloadContext() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "openship-db-access-gateway"),
            new Claim("client_id", "openship-db-access-gateway"),
            new Claim("principal_type", "workload"),
            new Claim("scope", IdentityApiRoutes.DbAccessGatewayScope),
        ], "test")),
    };

    private async Task<IStatusCodeHttpResult> GatewayGrantResultAsync(Guid id)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return Assert.IsAssignableFrom<IStatusCodeHttpResult>(await DbAccessGatewayEndpoints.GetGrant(id.ToString("D"),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            CancellationToken.None));
    }

    private async Task<DbAccessGatewayEndpoints.GrantStatusResponse> GatewayGrantAsync(Guid id)
    {
        var result = await GatewayGrantResultAsync(id);
        var ok = Assert.IsType<Ok<DbAccessGatewayEndpoints.GrantStatusResponse>>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        foreach (var field in new[] { "\"id\"", "\"status\"", "\"userId\"", "\"db\"", "\"level\"", "\"export\"", "\"expiresAt\"" })
            Assert.Contains(field, json);
        return ok.Value!;
    }

    private async Task AssertAuditAsync(string action, Guid id)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().AuditLogs.AsNoTracking()
            .AnyAsync(item => item.Action == action && item.ResourceId == id.ToString("D")));
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorCode", out var code) ? code.GetString() : null;

    /// <summary>errorCode of a ProblemHttpResult, null for any 2xx result.</summary>
    private static Task<string?> ErrorCodeAsync(IResult result)
    {
        if (result is ProblemHttpResult problem)
            return Task.FromResult(problem.ProblemDetails.Extensions.TryGetValue("errorCode", out var code) ? code?.ToString() : problem.StatusCode.ToString());
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;
        return Task.FromResult(status is >= 200 and < 300 ? null : status?.ToString());
    }

    /// <summary>Stands in for db-access-gateway and records what the BFF sent.</summary>
    private sealed class RecordingGateway : IHttpClientFactory
    {
        public sealed record Sent(string Path, string Token, string? Body);
        public List<Sent> Requests { get; } = [];

        public HttpClient CreateClient(string name) =>
            new(new Handler(this)) { BaseAddress = new Uri("http://db-access-gateway.test/") };

        private sealed class Handler(RecordingGateway owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                owner.Requests.Add(new Sent(request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Parameter ?? "", body));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"columns":["?column?"],"rows":[[1]],"truncated":false,"rows_affected":null,"notice":null}""",
                        Encoding.UTF8, "application/json"),
                };
            }
        }
    }
}
