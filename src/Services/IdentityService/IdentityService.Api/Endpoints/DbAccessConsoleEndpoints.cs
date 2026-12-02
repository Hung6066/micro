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
        // 18.3: AI assistant (server-side; the browser never sees the key, the model never sees data).
        group.MapPost("/{sessionId}/ai", AskAi);
        // Section 18 gateway calls (shapes in openship apps/db-access-gateway/README.md); bodies pass through unchanged.
        group.MapPost("/{sessionId}/rows", Rows);
        group.MapPost("/{sessionId}/normalize", Normalize);
        group.MapGet("/{sessionId}/stats", Stats);
        group.MapGet("/{sessionId}/advisor", (Guid grantId, string sessionId, HttpContext http, IdentityDbContext db,
                DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
                TimeProvider clock, CancellationToken ct) =>
            GetAsync(grantId, sessionId, "advisor", http, db, tokens, clients, options, clock, ct));
        group.MapPost("/{sessionId}/index-advisor", IndexAdvisor);
        group.MapGet("/{sessionId}/objects", Objects);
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

    /// <summary>18.2 row edit: key = full primary key (update/delete), values = columns to set (insert/update).</summary>
    public sealed record RowsRequest(string? Schema, string? Table, string? Op, Dictionary<string, System.Text.Json.JsonElement>? Key,
        Dictionary<string, System.Text.Json.JsonElement>? Values);

    private static readonly string[] RowOps = ["insert", "update", "delete"];
    private static readonly string[] StatsOrders = ["total", "mean", "calls"];
    private static readonly string[] ObjectTypes = ["policy", "trigger", "function", "extension", "role"];

    /// <summary>
    /// 18.2: one row insert/update/delete by primary key in the session transaction (write/ddl grants). The gateway
    /// checks the table and columns against the user's schema, never writes masked columns and answers 409 when the
    /// key does not match exactly one row.
    /// </summary>
    public static async Task<IResult> Rows(
        Guid grantId, string sessionId, RowsRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Schema) || request.Schema.Length > 63) errors["schema"] = ["Schema is required."];
        if (string.IsNullOrWhiteSpace(request.Table) || request.Table.Length > 63) errors["table"] = ["Table is required."];
        if (request.Op is null || !RowOps.Contains(request.Op)) errors["op"] = ["Use insert, update or delete."];
        var hasKey = request.Key is { Count: > 0 };
        var hasValues = request.Values is { Count: > 0 };
        if (request.Op == "insert" && (hasKey || !hasValues)) errors["values"] = ["Insert takes values and no key."];
        if (request.Op == "update" && (!hasKey || !hasValues)) errors["key"] = ["Update takes the primary key and values."];
        if (request.Op == "delete" && (!hasKey || hasValues)) errors["key"] = ["Delete takes the primary key only."];
        if ((request.Key?.Count ?? 0) + (request.Values?.Count ?? 0) > 1600) errors["values"] = ["Too many columns."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        var body = new Dictionary<string, object?> { ["schema"] = request.Schema, ["table"] = request.Table, ["op"] = request.Op };
        if (hasKey) body["key"] = request.Key;
        if (hasValues) body["values"] = request.Values;
        return await ForwardAsync(grantId, sessionId, "rows", body, http, db, tokens, clients, options, clock, writeOnly: true, ct);
    }

    /// <summary>18.3: literals to $n, nothing executed.</summary>
    public static async Task<IResult> Normalize(
        Guid grantId, string sessionId, ExportRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Sql) || request.Sql.Length > MaxSqlLength)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["sql"] = [$"SQL of 1-{MaxSqlLength} characters is required."] });
        return await ForwardAsync(grantId, sessionId, "normalize", new Dictionary<string, object?> { ["sql"] = request.Sql },
            http, db, tokens, clients, options, clock, writeOnly: false, ct);
    }

    /// <summary>18.4: pg_stat_statements for this database on the session's server (503 extension_missing until installed).</summary>
    public static Task<IResult> Stats(
        Guid grantId, string sessionId, string? order, int? limit, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (order is not null && !StatsOrders.Contains(order))
            return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["order"] = ["Use total, mean or calls."] }));
        if (limit is < 1 or > 100)
            return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["Use 1-100."] }));
        var query = new List<string>();
        if (order is not null) query.Add($"order={order}");
        if (limit is not null) query.Add($"limit={limit}");
        return GetAsync(grantId, sessionId, "stats" + (query.Count > 0 ? "?" + string.Join("&", query) : ""), http, db, tokens, clients, options, clock, ct);
    }

    /// <summary>18.6: hypothetical indexes (HypoPG) for one statement; the same guard as explain.</summary>
    public static Task<IResult> IndexAdvisor(
        Guid grantId, string sessionId, QueryRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct) =>
        StatementAsync("index-advisor", grantId, sessionId, request with { Offset = null }, http, db, tokens, clients, options, clock, ct);

    /// <summary>18.8: policies, triggers, functions, extensions or group roles visible to the grant's user.</summary>
    public static Task<IResult> Objects(
        Guid grantId, string sessionId, string? type, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (type is null || !ObjectTypes.Contains(type))
            return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Use policy, trigger, function, extension or role."] }));
        return GetAsync(grantId, sessionId, $"objects?type={type}", http, db, tokens, clients, options, clock, ct);
    }

    private static async Task<IResult> GetAsync(
        Guid grantId, string sessionId, string action, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (!IsSessionId(sessionId))
            return Results.NotFound();
        var (_, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;
        return await SendAsync(clients, HttpMethod.Get, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/{action}", token!, null, ct);
    }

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
                return GatewayBody(System.Text.Encoding.UTF8.GetString(bytes), (int)response.StatusCode);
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

    /// <param name="Description">write mode: what the user wants (their own words; no data should be pasted).</param>
    /// <param name="Sql">explain/fix: the statement; it is normalized by the gateway before anything is sent.</param>
    public sealed record AiRequest(string? Mode, string? Description, string? Sql, string? Sqlstate, string? Message);

    public sealed record AiResponse(string Sql, string Explanation, IReadOnlyList<string> Warnings, string Model);

    /// <summary>
    /// Design 18.3. Data minimization: only the schema metadata from the gateway (masked columns by name only), the
    /// statement normalized by the gateway (<c>POST /v1/sessions/{id}/normalize</c>; without it nothing is sent) and the
    /// error's sqlstate/message (never detail). 30 requests per hour per person; each request is audited with the mode,
    /// a hash of what was sent, the token counts and the model, never the content.
    /// </summary>
    public static async Task<IResult> AskAi(
        Guid grantId, string sessionId, AiRequest request, HttpContext http, IdentityDbContext db,
        DbAccessSessionTokenIssuer tokens, IHttpClientFactory clients, IOptionsMonitor<DbAccessOptions> options,
        IOptionsMonitor<DbAccessAiOptions> aiOptions, IDbAccessAiClient ai, TimeProvider clock, CancellationToken ct)
    {
        var settings = aiOptions.CurrentValue;
        if (!settings.Enabled)
            return DbAccessEndpoints.Problem(StatusCodes.Status404NotFound, "db_access_ai_disabled", "The AI assistant is not enabled.");
        var mode = request.Mode?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (mode is null || !DbAccessAiModes.All.Contains(mode))
            errors["mode"] = ["Use write, explain or fix."];
        var description = request.Description?.Trim();
        if (mode == DbAccessAiModes.Write && (string.IsNullOrEmpty(description) || description.Length > settings.MaxPromptChars))
            errors["description"] = [$"Describe the query in 1-{settings.MaxPromptChars} characters."];
        if (mode is DbAccessAiModes.Explain or DbAccessAiModes.Fix && (string.IsNullOrWhiteSpace(request.Sql) || request.Sql.Length > MaxSqlLength))
            errors["sql"] = [$"SQL of 1-{MaxSqlLength} characters is required."];
        if (mode == DbAccessAiModes.Fix && string.IsNullOrWhiteSpace(request.Message))
            errors["message"] = ["The error message is required to fix a statement."];
        if (!IsSessionId(sessionId))
            errors["sessionId"] = ["Invalid session id."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var (grant, token, error) = await AuthorizeAsync(grantId, http, db, tokens, options, clock, ct);
        if (error is not null) return error;

        // 30 requests per hour per person (Redis counter per clock hour; fails closed when Redis is down).
        var redis = http.RequestServices.GetService<StackExchange.Redis.IConnectionMultiplexer>();
        if (redis is not null)
        {
            try
            {
                var key = $"hishop:identity:dbaccess:ai:{grant!.RequestedBy:N}:{clock.GetUtcNow():yyyyMMddHH}";
                var count = await redis.GetDatabase().StringIncrementAsync(key);
                if (count == 1)
                    await redis.GetDatabase().KeyExpireAsync(key, TimeSpan.FromHours(1));
                if (count > settings.MaxRequestsPerHour)
                    return DbAccessEndpoints.Problem(StatusCodes.Status429TooManyRequests, "db_access_ai_rate_limited",
                        $"At most {settings.MaxRequestsPerHour} AI requests per hour.");
            }
            catch (StackExchange.Redis.RedisException)
            {
                return DbAccessEndpoints.Problem(StatusCodes.Status503ServiceUnavailable, "db_access_ai_unavailable",
                    "The AI assistant is unavailable right now.");
            }
        }

        var sessionPath = $"/v1/sessions/{Uri.EscapeDataString(sessionId)}";
        var (schemaStatus, schemaJson) = await GatewayJsonAsync(clients, HttpMethod.Get, $"{sessionPath}/schema", token!, null, ct);
        if (schemaStatus != 200 || schemaJson is null)
            return DbAccessEndpoints.Problem(StatusCodes.Status502BadGateway, "db_access_ai_schema_unavailable",
                "The schema could not be read from the gateway; open the session first.");
        string? normalized = null;
        if (mode is DbAccessAiModes.Explain or DbAccessAiModes.Fix)
        {
            var (status, normalizedJson) = await GatewayJsonAsync(clients, HttpMethod.Post, $"{sessionPath}/normalize", token!,
                new Dictionary<string, object?> { ["sql"] = request.Sql }, ct);
            normalized = status == 200 ? NormalizedText(normalizedJson) : null;
            if (normalized is null)
                // Never send a statement the gateway has not normalized: it can hold literals (personal data).
                return DbAccessEndpoints.Problem(StatusCodes.Status503ServiceUnavailable, "db_access_ai_normalize_unavailable",
                    "The gateway could not normalize the statement, so nothing was sent to the AI assistant.");
        }

        var aiRequest = new DbAccessAiRequest(
            mode!, DbAccessAiPrompt.Instructions, DbAccessAiPrompt.SchemaBlock(schemaJson.RootElement, settings.MaxSchemaChars),
            DbAccessAiPrompt.UserContent(mode!, description, normalized, Fit(request.Sqlstate, 5), Fit(request.Message, 500)),
            DbAccessAiPrompt.Effort(mode!), Math.Clamp(settings.MaxTokens, 1024, 64000), settings.Model);
        schemaJson.Dispose();

        DbAccessAiResult result;
        try
        {
            result = await ai.CompleteAsync(aiRequest, ct);
        }
        catch (DbAccessAiUnavailableException exception)
        {
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("DbAccess.Ai").LogWarning("db_access_ai_unavailable {Reason}", exception.Message);
            return DbAccessEndpoints.Problem(StatusCodes.Status503ServiceUnavailable, "db_access_ai_unavailable", "The AI assistant is not configured yet.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("DbAccess.Ai").LogWarning("db_access_ai_failed {Type}", exception.GetType().Name);
            return DbAccessEndpoints.Problem(StatusCodes.Status502BadGateway, "db_access_ai_failed", "The AI assistant did not answer; try again.");
        }

        await AdminAudit.LogAuthorizationChangeAsync(db, http, "DB_ACCESS_AI_REQUEST", "DbAccessGrant", grantId.ToString("D"),
            $"AI {mode} on {grant!.DbName}.", null,
            System.Text.Json.JsonSerializer.Serialize(new
            {
                Mode = mode, PromptSha256 = DbAccessAiPrompt.PromptHash(aiRequest), result.Model, result.InputTokens, result.OutputTokens,
                result.CacheReadTokens, result.Refused, result.RefusalCategory,
            }), ct);
        if (result.Refused)
            return DbAccessEndpoints.Problem(StatusCodes.Status422UnprocessableEntity, "db_access_ai_refused",
                "The AI assistant declined this request.");
        return Results.Ok(new AiResponse(result.Sql, result.Explanation, result.Warnings, result.Model));
    }

    private static string? NormalizedText(System.Text.Json.JsonDocument? json)
    {
        if (json is null) return null;
        using (json)
        {
            var root = json.RootElement;
            foreach (var name in new[] { "normalized", "statement_normalized", "sql" })
                if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
                    value.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                    return value.GetString();
            return null;
        }
    }

    private static string? Fit(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();

    private static async Task<(int Status, System.Text.Json.JsonDocument? Json)> GatewayJsonAsync(
        IHttpClientFactory clients, HttpMethod method, string path, string token, object? body, CancellationToken ct)
    {
        var client = clients.CreateClient(HttpClientName);
        using var message = NewRequest(method, path, token, body);
        try
        {
            using var response = await client.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
                return ((int)response.StatusCode, null);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return ((int)response.StatusCode, await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException && !ct.IsCancellationRequested)
        {
            return (502, null);
        }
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
            // Gateway bodies ({session_id}, {columns, rows, ...}, {plan}, schema, {error, message, sqlstate, position, hint, detail}) pass through.
            return GatewayBody(text, (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return GatewayUnavailable();
        }
    }

    /// <summary>
    /// Relays a gateway body. A gateway error <c>{error, message, sqlstate, position, hint, detail}</c> is sent as a
    /// complete problem (<c>type</c> + <c>errorCode</c> added, every gateway field kept): a body with only
    /// <c>error</c> is rewritten by the shared ErrorContractMiddleware into a bare "The request failed." problem,
    /// which hid why a statement was blocked or failed.
    /// </summary>
    public static IResult GatewayBody(string? text, int status)
    {
        var body = string.IsNullOrEmpty(text) ? "{}" : text;
        if (status < 400)
            return Results.Content(body, "application/json", null, status);
        System.Text.Json.Nodes.JsonObject? error = null;
        try
        {
            error = System.Text.Json.Nodes.JsonNode.Parse(body) as System.Text.Json.Nodes.JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
        }
        if (error is null || error["error"] is not System.Text.Json.Nodes.JsonValue codeNode ||
            !codeNode.TryGetValue<string>(out var code) || string.IsNullOrWhiteSpace(code))
            return Results.Content(body, "application/json", null, status);
        error["errorCode"] ??= code;
        error["type"] ??= $"https://his-hope.com/errors/{code}";
        error["status"] ??= status;
        if (error["title"] is null)
            error["title"] = error["message"] is System.Text.Json.Nodes.JsonValue m && m.TryGetValue<string>(out var message) && !string.IsNullOrWhiteSpace(message)
                ? message
                : "The database access gateway refused the request.";
        return Results.Content(error.ToJsonString(), "application/problem+json", null, status);
    }

    private static IResult GatewayUnavailable() =>
        DbAccessEndpoints.Problem(StatusCodes.Status502BadGateway, "db_access_gateway_unavailable", "The database access gateway did not answer.");

    private static bool IsSessionId(string value) =>
        value.Length is > 0 and <= 128 && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');
}
