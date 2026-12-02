using System.Security.Claims;
using System.Text.Json.Serialization;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// What db-access-gateway calls with its client_credentials token (client <c>openship-db-access-gateway</c>,
/// scope <c>openship.db-access.gateway</c>). Shapes follow contract section 16 of
/// openship docs/security/db-access-design.md exactly (plus 16.1 <c>source_reason</c> and the section 20
/// <c>tenantKey</c> / <c>tenant_key</c> fields of tenant-scoped grants).
/// </summary>
public static class DbAccessGatewayEndpoints
{
    public static void MapDbAccessGatewayEndpoints(this WebApplication app)
    {
        var group = app.MapGroup(IdentityApiRoutes.DbAccessGateway)
            .RequireAuthorization(IdentityServiceRegistrationExtensions.OpenShipDbAccessGatewayPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        group.MapGet("/grants/{id}", GetGrant).WithOpenApi();
        group.MapGet("/column-classification", GetColumnClassification).WithOpenApi();
        group.MapPost("/audit", PostAudit).WithOpenApi();

        // Automated response (Zero Trust 3.4): the platform lists and revokes open grants when a
        // critical alert fires, like the agent root grants.
        app.MapGet(IdentityApiRoutes.OpenShipDbAccessActiveGrants, ListOpenForWorkload)
            .RequireAuthorization(IdentityServiceRegistrationExtensions.OpenShipDbAccessRevokePolicy).WithOpenApi();
        app.MapPost(IdentityApiRoutes.OpenShipDbAccessRevokeGrants, RevokeForWorkload)
            .RequireAuthorization(IdentityServiceRegistrationExtensions.OpenShipDbAccessRevokePolicy).WithOpenApi();
    }

    public sealed record OpenGrantDto(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("email")] string Email,
        [property: JsonPropertyName("db")] string Db,
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("expiresAt")] DateTime? ExpiresAt);

    /// <param name="Reason">Who/why, e.g. "automated: FalcoCritical on pg-53". Required.</param>
    /// <param name="UserId">Only this person's grants.</param>
    /// <param name="Db">Only grants on this database.</param>
    public sealed record AutomatedRevokeRequest(string? Reason, Guid? UserId, string? Db);

    public sealed record AutomatedRevokeResponse(int RevokedGrants, IReadOnlyList<OpenGrantDto> Grants, DateTime RevokedAt);

    public static async Task<IResult> ListOpenForWorkload(HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var now = clock.GetUtcNow().UtcDateTime;
        await DbAccessEndpoints.ExpireStaleAsync(db, now, ct);
        var grants = await db.DbAccessGrants.AsNoTracking()
            .Where(item => item.Status == DbAccessGrant.StatusActive || item.Status == DbAccessGrant.StatusPending)
            .OrderBy(item => item.RequestedAt).Take(500).ToListAsync(ct);
        return Results.Ok(grants.Select(item => new OpenGrantDto(item.Id.ToString("D"), item.Status, item.RequestedBy.ToString("D"),
            item.RequestedByEmail, item.DbName, item.Level,
            item.ExpiresAt is { } end ? DateTime.SpecifyKind(end, DateTimeKind.Utc) : null)).ToArray());
    }

    public static async Task<IResult> RevokeForWorkload(
        AutomatedRevokeRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            return DbAccessEndpoints.Problem(StatusCodes.Status400BadRequest, "db_access_revoke_reason_required",
                "A reason of at most 500 characters is required.");
        if (request.Db is { Length: > 0 } && !DbAccessPolicy.IsValidDbName(request.Db))
            return DbAccessEndpoints.Problem(StatusCodes.Status400BadRequest, "invalid_db", "db must be a database name.");
        var clientId = http.User.FindFirstValue(HisHopeProtocolConstants.Claims.ClientId)
                       ?? http.User.FindFirstValue(HisHopeProtocolConstants.Claims.AuthorizedParty);
        if (string.IsNullOrWhiteSpace(clientId))
            return Results.Forbid();
        var now = clock.GetUtcNow().UtcDateTime;
        var revoked = await His.Hope.IdentityService.Api.DbAccess.DbAccessAutomatedRevocation.RevokeAsync(db, request.UserId, request.Db,
            reason, $"automated: {clientId}", http.TraceIdentifier, now, ct);
        return Results.Ok(new AutomatedRevokeResponse(revoked.Count,
            revoked.Select(item => new OpenGrantDto(item.Id.ToString("D"), DbAccessGrant.StatusRevoked, item.UserId.ToString("D"),
                item.Email, item.Db, item.Level, null)).ToArray(), DateTime.SpecifyKind(now, DateTimeKind.Utc)));
    }

    /// <summary><c>GET /api/v1/db-access/grants/{grant_id}</c> response (B -> A).</summary>
    public sealed record GrantStatusResponse(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("db")] string Db,
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("export")] bool Export,
        [property: JsonPropertyName("expiresAt")] string ExpiresAt,
        [property: JsonPropertyName("tenantKey")] string? TenantKey = null);

    /// <summary>One row of <c>GET /api/v1/db-access/column-classification?db=</c>.</summary>
    public sealed record ColumnRuleResponse(
        [property: JsonPropertyName("schema")] string Schema,
        [property: JsonPropertyName("table")] string Table,
        [property: JsonPropertyName("column")] string Column,
        [property: JsonPropertyName("label")] string Label,
        [property: JsonPropertyName("mask")] string Mask);

    /// <summary>Statement audit record (contract section 16 + optional <c>source_reason</c> from 16.1).</summary>
    public sealed record AuditRecordRequest(
        [property: JsonPropertyName("time")] DateTimeOffset? Time,
        [property: JsonPropertyName("grant_id")] string? GrantId,
        [property: JsonPropertyName("user_id")] string? UserId,
        [property: JsonPropertyName("email")] string? Email,
        [property: JsonPropertyName("db")] string? Db,
        [property: JsonPropertyName("level")] string? Level,
        [property: JsonPropertyName("source")] string? Source,
        [property: JsonPropertyName("source_reason")] string? SourceReason,
        [property: JsonPropertyName("statement_fingerprint")] string? StatementFingerprint,
        [property: JsonPropertyName("statement_normalized")] string? StatementNormalized,
        [property: JsonPropertyName("statement_sha256")] string? StatementSha256,
        [property: JsonPropertyName("rows_returned")] long? RowsReturned,
        [property: JsonPropertyName("rows_affected")] long? RowsAffected,
        [property: JsonPropertyName("duration_ms")] long? DurationMs,
        [property: JsonPropertyName("outcome")] string? Outcome,
        [property: JsonPropertyName("block_reason")] string? BlockReason,
        [property: JsonPropertyName("masked")] bool? Masked,
        [property: JsonPropertyName("export_sha256")] string? ExportSha256,
        [property: JsonPropertyName("tenant_key")] string? TenantKey = null);

    public static async Task<IResult> GetGrant(string id, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var grantId))
            return Results.NotFound();
        var grant = await db.DbAccessGrants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == grantId, ct);
        // A request that was never active is not a grant the gateway can hold a session for.
        if (grant is null || grant.ActivatedAt is null)
            return Results.NotFound();
        var now = clock.GetUtcNow().UtcDateTime;
        var expiresAt = DateTime.SpecifyKind(grant.ExpiresAt ?? grant.ActivatedAt.Value, DateTimeKind.Utc);
        return Results.Ok(new GrantStatusResponse(
            grant.Id.ToString("D"), DbAccessPolicy.ContractStatus(grant.Status, grant.ExpiresAt, now),
            grant.RequestedBy.ToString("D"), grant.DbName, grant.Level, grant.Export,
            expiresAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture), grant.TenantKey));
    }

    public static async Task<IResult> GetColumnClassification(string? db, IdentityDbContext context, CancellationToken ct)
    {
        if (!DbAccessPolicy.IsValidDbName(db))
            return DbAccessEndpoints.Problem(StatusCodes.Status400BadRequest, "invalid_db", "db must be a database name.");
        var rows = await context.DbColumnClassifications.AsNoTracking().Where(item => item.Db == db)
            .OrderBy(item => item.SchemaName).ThenBy(item => item.TableName).ThenBy(item => item.ColumnName)
            .Select(item => new ColumnRuleResponse(item.SchemaName, item.TableName, item.ColumnName, item.Label, item.Mask))
            .ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static readonly string[] Sources = ["replica", "leader"];
    private static readonly string[] Outcomes = ["ok", "blocked", "error"];

    public static async Task<IResult> PostAudit(AuditRecordRequest? record, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (record is null)
            return DbAccessEndpoints.Problem(StatusCodes.Status400BadRequest, "invalid_audit_record", "Body is required.");
        var errors = new List<string>();
        if (record.Time is null) errors.Add("time");
        if (string.IsNullOrWhiteSpace(record.GrantId) || record.GrantId.Length > 64) errors.Add("grant_id");
        if (string.IsNullOrWhiteSpace(record.UserId) || record.UserId.Length > 64) errors.Add("user_id");
        if (!DbAccessPolicy.IsValidDbName(record.Db)) errors.Add("db");
        if (record.Level is null || !DbAccessPolicy.Levels.Contains(record.Level)) errors.Add("level");
        if (record.Source is null || !Sources.Contains(record.Source)) errors.Add("source");
        if (record.Outcome is null || !Outcomes.Contains(record.Outcome)) errors.Add("outcome");
        if (!IsSha256(record.StatementSha256)) errors.Add("statement_sha256");
        if (record.ExportSha256 is not null && !IsSha256(record.ExportSha256)) errors.Add("export_sha256");
        if (record.RowsReturned is null or < 0) errors.Add("rows_returned");
        if (record.RowsAffected is null or < 0) errors.Add("rows_affected");
        if (record.DurationMs is null or < 0) errors.Add("duration_ms");
        if (record.Masked is null) errors.Add("masked");
        if (record.TenantKey is not null && !DbAccessPolicy.IsValidTenantKey(record.TenantKey)) errors.Add("tenant_key");
        if (errors.Count > 0)
            return DbAccessEndpoints.Problem(StatusCodes.Status400BadRequest, "invalid_audit_record",
                $"Invalid or missing fields: {string.Join(", ", errors)}.");

        var clientId = http.User.FindFirstValue(HisHopeProtocolConstants.Claims.ClientId)
                       ?? http.User.FindFirstValue(HisHopeProtocolConstants.Claims.AuthorizedParty) ?? "unknown";
        db.DbAccessAuditRecords.Add(new DbAccessAuditRecord
        {
            Id = Guid.NewGuid(),
            Time = record.Time!.Value.UtcDateTime,
            ReceivedAt = clock.GetUtcNow().UtcDateTime,
            GrantId = Guid.TryParse(record.GrantId, out var grantId) ? grantId : null,
            GrantIdRaw = record.GrantId!,
            UserId = record.UserId!,
            Email = Fit(record.Email, 256),
            Db = record.Db!,
            Level = record.Level!,
            TenantKey = record.TenantKey,
            Source = record.Source!,
            SourceReason = Fit(record.SourceReason, 500),
            StatementFingerprint = Fit(record.StatementFingerprint, 64),
            StatementNormalized = Fit(record.StatementNormalized, 8000),
            StatementSha256 = record.StatementSha256!.ToLowerInvariant(),
            RowsReturned = record.RowsReturned!.Value,
            RowsAffected = record.RowsAffected!.Value,
            DurationMs = record.DurationMs!.Value,
            Outcome = record.Outcome!,
            BlockReason = Fit(record.BlockReason, 500),
            Masked = record.Masked!.Value,
            ExportSha256 = record.ExportSha256?.ToLowerInvariant(),
            ClientId = Fit(clientId, 128)!,
        });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string? Fit(string? value, int max) =>
        value is null ? null : value.Length > max ? value[..max] : value;
}
