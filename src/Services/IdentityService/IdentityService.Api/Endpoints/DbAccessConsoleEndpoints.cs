using System.Net.Http.Headers;
using System.Net.Http.Json;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.DbAccess;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// BFF of the admin-app SQL console: the browser talks to IdentityService only; IdentityService checks
/// the grant belongs to the caller and is active, mints a fresh session token (contract 16, &lt;= 15 min)
/// for every call and forwards to db-access-gateway (16.1: Bearer token on every <c>/v1/sessions/*</c> call).
/// </summary>
public static class DbAccessConsoleEndpoints
{
    public const string HttpClientName = "db-access-gateway";
    private const int MaxSqlLength = 100_000;

    public static void MapDbAccessConsoleEndpoints(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("/db-access/grants/{grantId:guid}/sessions").RequireOperatorPortal();
        group.MapPost("", OpenSession);
        group.MapPost("/{sessionId}/query", Query);
        // 16.2: advanced console calls.
        group.MapPost("/{sessionId}/explain", Explain);
        group.MapGet("/{sessionId}/schema", Schema);
        group.MapPost("/{sessionId}/cancel", (Guid grantId, string sessionId, HttpContext http, IdentityDbContext db,
                DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
                TimeProvider clock, CancellationToken ct) =>
            ForwardAsync(grantId, sessionId, "cancel", null, http, db, tokens, clients, options, clock, writeOnly: false, ct));
        group.MapPost("/{sessionId}/commit", (Guid grantId, string sessionId, HttpContext http, IdentityDbContext db,
                DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
                TimeProvider clock, CancellationToken ct) =>
            ForwardAsync(grantId, sessionId, "commit", null, http, db, tokens, clients, options, clock, writeOnly: true, ct));
        group.MapPost("/{sessionId}/rollback", (Guid grantId, string sessionId, HttpContext http, IdentityDbContext db,
                DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
                TimeProvider clock, CancellationToken ct) =>
            ForwardAsync(grantId, sessionId, "rollback", null, http, db, tokens, clients, options, clock, writeOnly: true, ct));
        group.MapPost("/{sessionId}/export", Export);
        group.MapDelete("/{sessionId}", CloseSession);
        // 18.7: a chart image is an export of (masked) result data: export flag + audit, nothing sent anywhere else.
        admin.MapGroup("/db-access/grants/{grantId:guid}/chart-exports").RequireOperatorPortal().MapPost("", RecordChartExport);
    }

    /// <param name="Sha256">Hex sha256 of the exported PNG.</param>
    public sealed record ChartExportRequest(string? ChartType, string[]? Columns, int RowCount, string? Sha256);

    private static readonly string[] ChartTypes = ["bar", "line", "area", "pie", "scatter"];

    /// <summary>
    /// Records a PNG export of a chart drawn in the browser from a query result (design 18.7). Same rules as CSV
    /// export: the server flag, the grant's export flag, the caller's own active grant. Audited with the chart type,
    /// column names, row count and image hash (never values).
    /// </summary>
    public static async Task<IResult> RecordChartExport(
        Guid grantId, ChartExportRequest request, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (!options.CurrentValue.ExportEnabled)
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_export_disabled", "Export is not enabled.");
        var columns = (request.Columns ?? []).Where(column => !string.IsNullOrWhiteSpace(column)).Select(column => column.Trim()).ToArray();
        if (request.ChartType is null || !ChartTypes.Contains(request.ChartType) || columns.Length is 0 or > 16 ||
            columns.Any(column => column.Length > 128) || request.RowCount is < 0 or > 10_000 ||
            request.Sha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["chart"] = ["Chart type, 1-16 column names, a row count of 0-10 000 and the image sha256 are required."],
            });
        if (await DbAccessEndpoints.ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        var grant = await db.DbAccessGrants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == grantId, ct);
        if (grant is null || grant.RequestedBy != actor.Id)
            return DbAccessEndpoints.Problem(StatusCodes.Status404NotFound, "db_access_grant_not_found", "The grant does not exist.");
        if (DbAccessPolicy.ContractStatus(grant.Status, grant.ExpiresAt, clock.GetUtcNow().UtcDateTime) != "active")
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_grant_inactive", "The grant is not active any more.");
        if (!grant.Export)
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_export_not_granted", "This grant does not include export.");
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "DB_ACCESS_CHART_EXPORT", "DbAccessGrant", grantId.ToString("D"),
            $"Chart PNG exported from {grant.DbName} ({request.ChartType}, {request.RowCount} rows).", null,
            System.Text.Json.JsonSerializer.Serialize(new { grant.DbName, request.ChartType, Columns = columns, request.RowCount, Sha256 = request.Sha256.ToLowerInvariant() }),
            ct);
        return Results.NoContent();
    }

    /// <param name="Offset">16.2: 0-900 in steps of 100 ("load more" within the 1 000-row limit).</param>
    public sealed record QueryRequest(string? Sql, string? Source, string? Reason, int? Offset = null);

    public sealed record ExportRequest(string? Sql);

    public static async Task<IResult> OpenSession(
        Guid grantId, HttpContext http, IdentityDbContext db, DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients,
        IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var (grant, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        return await SendAsync(clients, HttpMethod.Post, "/v1/sessions", token!, null, ct);
    }

    public static Task<IResult> Query(
        Guid grantId, string sessionId, QueryRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct) =>
        StatementAsync("query", grantId, sessionId, request, http, db, tokens, clients, options, clock, ct);

    /// <summary>16.2: EXPLAIN (FORMAT JSON, VERBOSE, COSTS) without ANALYZE; the gateway checks the statement like a query.</summary>
    public static Task<IResult> Explain(
        Guid grantId, string sessionId, QueryRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct) =>
        StatementAsync("explain", grantId, sessionId, request with { Offset = null }, http, db, tokens, clients, options, clock, ct);

    /// <summary>16.2: tables, columns, keys and functions the grant's database user can see (cached 5 min by the gateway).</summary>
    public static async Task<IResult> Schema(
        Guid grantId, string sessionId, bool? refresh, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (!IsSessionId(sessionId))
            return Results.NotFound();
        var (_, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        var path = $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/schema" + (refresh == true ? "?refresh=1" : "");
        return await SendAsync(clients, HttpMethod.Get, path, token!, null, ct);
    }

    private static async Task<IResult> StatementAsync(
        string action, Guid grantId, string sessionId, QueryRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Offset is { } offset && (offset < 0 || offset > 900 || offset % 100 != 0))
            errors["offset"] = ["Use 0-900 in steps of 100."];
        if (string.IsNullOrWhiteSpace(request.Sql) || request.Sql.Length > MaxSqlLength)
            errors["sql"] = [$"SQL of 1-{MaxSqlLength} characters is required."];
        if (request.Source is not (null or "replica" or "leader"))
            errors["source"] = ["Use replica or leader."];
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (reason is { Length: > 500 })
            errors["reason"] = ["At most 500 characters."];
        if (!IsSessionId(sessionId))
            errors["sessionId"] = ["Invalid session id."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var (grant, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        // 16.1: a leader read on a read grant needs a reason (it goes to the audit as source_reason).
        if (request.Source == "leader" && DbAccessPolicy.IsReadLevel(grant!.Level) && (reason is null || reason.Length < 5))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["Reading from the leader needs a reason."] });
        var body = new Dictionary<string, object?> { ["sql"] = request.Sql };
        if (request.Source is not null) body["source"] = request.Source;
        if (reason is not null) body["reason"] = reason;
        if (request.Offset is { } rowOffset) body["offset"] = rowOffset;
        return await SendAsync(clients, HttpMethod.Post, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/{action}", token!, body, ct);
    }

    public static async Task<IResult> Export(
        Guid grantId, string sessionId, ExportRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (!options.CurrentValue.ExportEnabled)
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_export_disabled", "Export is not enabled.");
        if (string.IsNullOrWhiteSpace(request.Sql) || request.Sql.Length > MaxSqlLength || !IsSessionId(sessionId))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["sql"] = [$"SQL of 1-{MaxSqlLength} characters is required."] });
        var (grant, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        if (!grant!.Export)
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_export_not_granted", "This grant does not include export.");

        var client = clients.CreateClient(HttpClientName);
        using var message = NewRequest(HttpMethod.Post, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/export", token!,
            new Dictionary<string, object?> { ["sql"] = request.Sql });
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return GatewayUnavailable();
        }
        using (response)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (!response.IsSuccessStatusCode)
                return Results.Content(System.Text.Encoding.UTF8.GetString(bytes), "application/json", null, (int)response.StatusCode);
            http.Response.Headers.CacheControl = "no-store";
            foreach (var header in new[] { "x-export-sha256", "x-export-rows", "x-export-truncated" })
                if (response.Headers.TryGetValues(header, out var values))
                    http.Response.Headers[header] = values.FirstOrDefault();
            return Results.File(bytes, "text/csv; charset=utf-8", $"{grant.DbName}-{DateTime.UtcNow:yyyyMMddHHmmss}.csv");
        }
    }

    public static async Task<IResult> CloseSession(
        Guid grantId, string sessionId, HttpContext http, IdentityDbContext db, DbAccessSessionTokenIssuer tokens,
        IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (!IsSessionId(sessionId))
            return Results.NotFound();
        var (_, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        return await SendAsync(clients, HttpMethod.Delete, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}", token!, null, ct);
    }

    public static async Task<IResult> ForwardAsync(
        Guid grantId, string sessionId, string action, object? body, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, bool writeOnly, CancellationToken ct)
    {
        if (!IsSessionId(sessionId))
            return Results.NotFound();
        var (grant, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        if (writeOnly && grant!.Level is not (DbAccessPolicy.LevelWrite or DbAccessPolicy.LevelDdl))
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_not_write", "Only write and ddl grants have transactions.");
        return await SendAsync(clients, HttpMethod.Post, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/{action}", token!, body, ct);
    }

    /// <summary>A grant this close to its end gets no new session token (the gateway would close it at once).</summary>
    public static readonly TimeSpan GrantEndingMargin = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The caller must own an active grant and have a second factor in this session. Every refusal is logged at
    /// Warning with its reason code (grant and user ids only) and answered with its own errorCode.
    /// </summary>
    private static async Task<(DbAccessGrant? Grant, string? Token, IResult? Error)> AuthorizeAsync(
        Guid grantId, HttpContext http, IdentityDbContext db, DbAccessSessionTokenIssuer tokens,
        IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var logger = http.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger("DbAccess.Console");
        (DbAccessGrant?, string?, IResult?) Refuse(int status, string code, string detail, Guid? userId)
        {
            logger?.LogWarning("db_access_console_refused {Reason} grant {GrantId} user {UserId} path {Path}",
                code, grantId, userId, http.Request.Path.Value);
            return (null, null, DbAccessEndpoints.Problem(status, code, detail));
        }

        if (!options.CurrentValue.Enabled)
            return Refuse(StatusCodes.Status404NotFound, "db_access_disabled", "Database access is disabled.", null);
        if (await DbAccessEndpoints.ResolveActorAsync(http, db, ct) is not { } actor)
            return Refuse(StatusCodes.Status403Forbidden, "db_access_unknown_user", "Your account could not be resolved; sign in again.", null);
        var grant = await db.DbAccessGrants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == grantId, ct);
        // Someone else's grant looks like a missing one.
        if (grant is null || grant.RequestedBy != actor.Id)
            return Refuse(StatusCodes.Status404NotFound, "db_access_grant_not_found", "The grant does not exist.", actor.Id);
        var now = clock.GetUtcNow().UtcDateTime;
        if (DbAccessPolicy.ContractStatus(grant.Status, grant.ExpiresAt, now) != "active")
            return Refuse(StatusCodes.Status403Forbidden, "db_access_grant_inactive", "The grant is not active any more.", actor.Id);
        if (grant.ExpiresAt is { } end && end - now < GrantEndingMargin)
            return Refuse(StatusCodes.Status403Forbidden, "db_access_grant_ending",
                "The grant ends in a few seconds; request a new one to keep working.", actor.Id);
        if (grant.RequiresPasskey && !Application.Assurance.AssuranceClaimResolver.ResolveFactors(http.User).Contains("passkey"))
        {
            logger?.LogWarning("db_access_console_refused {Reason} grant {GrantId} user {UserId} path {Path}",
                "passkey_step_up_required", grantId, actor.Id, http.Request.Path.Value);
            return (null, null, DbAccessEndpoints.PasskeyRequired());
        }
        if (DbAccessSessionTokenIssuer.ResolveAmr(http.User) is null)
            return Refuse(StatusCodes.Status403Forbidden, "db_access_mfa_session_required",
                "This sign-in has no second factor; sign in again with MFA or a passkey to use the SQL console.", actor.Id);
        var issued = await tokens.IssueAsync(http.User, grant, actor.Email, ct);
        if (issued is null)
            return Refuse(StatusCodes.Status403Forbidden, "db_access_token_unavailable",
                "A session token could not be issued for this grant; reload the page or request a new grant.", actor.Id);
        return (grant, issued.Token, null);
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string path, string token, object? body)
    {
        var message = new HttpRequestMessage(method, path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
            message.Content = JsonContent.Create(body);
        return message;
    }

    private static async Task<IResult> SendAsync(IHttpClientFactory clients, HttpMethod method, string path, string token, object? body, CancellationToken ct)
    {
        var client = clients.CreateClient(HttpClientName);
        using var message = NewRequest(method, path, token, body);
        try
        {
            using var response = await client.SendAsync(message, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
                return Results.NoContent();
            var text = await response.Content.ReadAsStringAsync(ct);
            // Gateway bodies ({session_id}, {columns, rows, ...}, {plan}, schema, {error, message, sqlstate, position, hint, detail}) pass through unchanged.
            return Results.Content(string.IsNullOrEmpty(text) ? "{}" : text, "application/json", null, (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return GatewayUnavailable();
        }
    }

    private static IResult GatewayUnavailable() =>
        DbAccessEndpoints.Problem(StatusCodes.Status502BadGateway, "db_access_gateway_unavailable", "The database access gateway did not answer.");

    private static bool IsSessionId(string value) =>
        value.Length is > 0 and <= 128 && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');
}
