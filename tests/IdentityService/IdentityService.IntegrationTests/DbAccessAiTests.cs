using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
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
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>Design 18.3: the AI assistant endpoint (off by default, minimized input, rate limit, audit without content).</summary>
[Collection("IdentityServiceIntegration")]
public sealed class DbAccessAiTests(IdentityServiceTestFixture fixture)
{
    private const string Schema = """{"schemas":[{"name":"public","tables":[{"name":"leads","columns":[{"name":"id","type":"bigint","pk":true},{"name":"email","type":"text","masked":true}]}]}]}""";

    [Fact]
    public async Task Disabled_by_default_returns_404_and_calls_nothing()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var grantId = await SeedActiveGrantAsync(scope);
        var gateway = new FakeGateway();
        var ai = new FakeAi();
        var result = await Ask(scope, grantId, new("write", "count leads", null, null, null), gateway, ai, new DbAccessAiOptions());
        Assert.Equal(StatusCodes.Status404NotFound, Status(result));
        Assert.Empty(gateway.Requests);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task Write_sends_only_schema_metadata_and_the_description_and_is_audited_without_content()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        await ResetRateLimitAsync(scope);
        var grantId = await SeedActiveGrantAsync(scope);
        var gateway = new FakeGateway();
        var ai = new FakeAi();

        var result = await Ask(scope, grantId, new("write", "count leads per day", null, null, null), gateway, ai, Enabled());
        var ok = Assert.IsType<Ok<DbAccessConsoleEndpoints.AiResponse>>(result);
        Assert.Equal("SELECT 1", ok.Value!.Sql);
        Assert.Equal(["GET /v1/sessions/s1/schema"], gateway.Requests);

        var sent = Assert.Single(ai.Requests);
        Assert.Equal("medium", sent.Effort);
        Assert.Contains("public.leads(id bigint PK, email masked)", sent.SchemaBlock);
        Assert.DoesNotContain("email text", sent.SchemaBlock);
        Assert.Contains("count leads per day", sent.UserContent);

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var audit = await db.AuditLogs.AsNoTracking()
            .Where(item => item.Action == "AUTHZ_DB_ACCESS_AI_REQUEST" && item.ResourceId == grantId.ToString("D")).SingleAsync();
        Assert.Contains(DbAccessAiPrompt.PromptHash(sent), audit.AfterJson);
        Assert.DoesNotContain("count leads", (audit.AfterJson ?? "") + (audit.Details ?? ""));
    }

    [Fact]
    public async Task Explain_and_fix_send_the_gateway_normalized_statement_never_the_original()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        await ResetRateLimitAsync(scope);
        var grantId = await SeedActiveGrantAsync(scope);
        var gateway = new FakeGateway(normalize: """{"normalized":"SELECT * FROM leads WHERE email = $1"}""");
        var ai = new FakeAi();

        var result = await Ask(scope, grantId,
            new("fix", null, "SELECT * FROM leads WHERE email = 'a@b.c'", "42703", "column \"emial\" does not exist"), gateway, ai, Enabled());
        Assert.IsType<Ok<DbAccessConsoleEndpoints.AiResponse>>(result);
        Assert.Equal(["GET /v1/sessions/s1/schema", "POST /v1/sessions/s1/normalize"], gateway.Requests);
        var sent = Assert.Single(ai.Requests);
        Assert.Contains("email = $1", sent.UserContent);
        Assert.Contains("[42703]", sent.UserContent);
        Assert.DoesNotContain("a@b.c", sent.UserContent + sent.SchemaBlock);
    }

    [Fact]
    public async Task Without_normalization_nothing_is_sent()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        await ResetRateLimitAsync(scope);
        var grantId = await SeedActiveGrantAsync(scope);
        var gateway = new FakeGateway(normalizeStatus: HttpStatusCode.NotFound);
        var ai = new FakeAi();

        var result = await Ask(scope, grantId, new("explain", null, "SELECT 'x'", null, null), gateway, ai, Enabled());
        Assert.Equal("db_access_ai_normalize_unavailable", ErrorCode(result));
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task Validation_refusal_and_rate_limit()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        await ResetRateLimitAsync(scope);
        var grantId = await SeedActiveGrantAsync(scope);
        var gateway = new FakeGateway();

        Assert.Equal(StatusCodes.Status400BadRequest, Status(await Ask(scope, grantId, new("poem", "x", null, null, null), gateway, new FakeAi(), Enabled())));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await Ask(scope, grantId, new("fix", null, "SELECT 1", null, null), gateway, new FakeAi(), Enabled())));
        Assert.Equal(StatusCodes.Status400BadRequest, Status(await Ask(scope, grantId, new("write", "", null, null, null), gateway, new FakeAi(), Enabled())));

        var refused = await Ask(scope, grantId, new("write", "something", null, null, null), gateway, new FakeAi(refuse: true), Enabled(2));
        Assert.Equal("db_access_ai_refused", ErrorCode(refused));
        Assert.IsType<Ok<DbAccessConsoleEndpoints.AiResponse>>(
            await Ask(scope, grantId, new("write", "something", null, null, null), gateway, new FakeAi(), Enabled(2)));
        var limited = await Ask(scope, grantId, new("write", "something", null, null, null), gateway, new FakeAi(), Enabled(2));
        Assert.Equal(StatusCodes.Status429TooManyRequests, Status(limited));

        var unconfigured = await Ask(scope, grantId, new("write", "something", null, null, null), gateway, new FakeAi(unavailable: true), Enabled());
        Assert.Equal("db_access_ai_unavailable", ErrorCode(unconfigured));
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static DbAccessAiOptions Enabled(int perHour = 1000) => new() { Enabled = true, MaxRequestsPerHour = perHour };

    private static Task<IResult> Ask(AsyncServiceScope scope, Guid grantId, DbAccessConsoleEndpoints.AiRequest request,
        FakeGateway gateway, FakeAi ai, DbAccessAiOptions settings) =>
        DbAccessConsoleEndpoints.AskAi(grantId, "s1", request, AdminContext(scope),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<DbAccessSessionTokenIssuer>(), gateway,
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(), new Monitor<DbAccessAiOptions>(settings), ai,
            scope.ServiceProvider.GetRequiredService<TimeProvider>(), CancellationToken.None);

    private static async Task ResetRateLimitAsync(AsyncServiceScope scope)
    {
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>();
        await redis.GetDatabase().KeyDeleteAsync($"hishop:identity:dbaccess:ai:{IdentityTestData.AdminId:N}:{clock.GetUtcNow():yyyyMMddHH}");
    }

    private static async Task<Guid> SeedActiveGrantAsync(AsyncServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTime.UtcNow;
        var grant = new DbAccessGrant
        {
            Id = Guid.NewGuid(), DatabaseId = Guid.NewGuid(), DbName = $"itest_{Guid.NewGuid():N}"[..20], DataClass = "internal", Level = "read",
            Reason = "AI assistant test", DurationMinutes = 60, ApproverGroupKey = DbAccessPolicy.DefaultApproverGroup,
            Status = DbAccessGrant.StatusActive, RequestedBy = IdentityTestData.AdminId, RequestedByEmail = IdentityTestData.AdminEmail,
            RequestedAt = now, PendingUntil = now.AddHours(1), ActivatedAt = now, ExpiresAt = now.AddMinutes(60),
        };
        db.DbAccessGrants.Add(grant);
        await db.SaveChangesAsync();
        return grant.Id;
    }

    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private static string? ErrorCode(IResult result) =>
        Assert.IsType<ProblemHttpResult>(result).ProblemDetails.Extensions.TryGetValue("errorCode", out var code) ? code?.ToString() : null;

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

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeAi(bool refuse = false, bool unavailable = false) : IDbAccessAiClient
    {
        public List<DbAccessAiRequest> Requests { get; } = [];

        public Task<DbAccessAiResult> CompleteAsync(DbAccessAiRequest request, CancellationToken ct)
        {
            if (unavailable) throw new DbAccessAiUnavailableException("api_key_missing");
            Requests.Add(request);
            return Task.FromResult(refuse
                ? new DbAccessAiResult("", "", [], "claude-opus-5-5", 10, 0, 0, true, "cyber")
                : new DbAccessAiResult("SELECT 1", "Counts rows.", [], "claude-opus-5-5", 100, 20, 80, false, null));
        }
    }

    private sealed class FakeGateway(string normalize = """{"normalized":"SELECT $1"}""", HttpStatusCode normalizeStatus = HttpStatusCode.OK)
        : IHttpClientFactory
    {
        public List<string> Requests { get; } = [];
        public string Normalize { get; } = normalize;
        public HttpStatusCode NormalizeStatus { get; } = normalizeStatus;

        public HttpClient CreateClient(string name) => new(new Handler(this)) { BaseAddress = new Uri("http://db-access-gateway.test/") };

        private sealed class Handler(FakeGateway owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                owner.Requests.Add($"{request.Method.Method} {path}");
                var (status, body) = path.EndsWith("/normalize", StringComparison.Ordinal)
                    ? (owner.NormalizeStatus, owner.Normalize)
                    : (HttpStatusCode.OK, Schema);
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }
    }
}
