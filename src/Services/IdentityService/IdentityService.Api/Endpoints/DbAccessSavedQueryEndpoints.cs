using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Saved queries of the SQL console (design section 17), per person and database. A member of openship-db-readers
/// (or an approver group) can share one: it is then visible, read-only and with its full text (literals included,
/// as the user chose), to people who hold an active grant on that database right now. Membership alone never
/// shows it: literals from a database's queries only reach people who can read that database anyway.
/// The text itself is never written to logs or audit.
/// </summary>
public static class DbAccessSavedQueryEndpoints
{
    public const int MaxPerUser = 200;
    public const int MaxSqlLength = 100_000;

    public static void MapDbAccessSavedQueryEndpoints(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("/db-access/saved-queries").RequireOperatorPortal();
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
        group.MapPost("/{id:guid}/share", Share);
    }

    public sealed record ShareRequest(bool Shared);

    public sealed record SavedQueryRequest(string? Db, string? Name, string? Sql);

    /// <param name="Mine">False for a query someone else shared (read-only).</param>
    public sealed record SavedQueryDto(
        Guid Id, string Db, string Name, string Sql, DateTime CreatedAt, DateTime UpdatedAt, bool Shared, bool Mine, string? OwnerEmail);

    public static async Task<IResult> List(string? db, HttpContext http, IdentityDbContext context, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var query = context.DbAccessSavedQueries.AsNoTracking().Where(item => item.UserId == me);
        if (!string.IsNullOrWhiteSpace(db))
            query = query.Where(item => item.Db == db);
        var own = await query.OrderBy(item => item.Db).ThenBy(item => item.Name).Take(MaxPerUser).ToListAsync(ct);

        // Shared by others: only for databases the caller holds an active grant on right now.
        var now = DateTime.UtcNow;
        var readable = await context.DbAccessGrants.AsNoTracking()
            .Where(item => item.RequestedBy == me && item.Status == DbAccessGrant.StatusActive && item.ExpiresAt > now)
            .Select(item => item.DbName).Distinct().ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(db))
            readable = readable.Where(name => name == db).ToList();
        var shared = readable.Count == 0
            ? []
            : await (from item in context.DbAccessSavedQueries.AsNoTracking()
                     join owner in context.Users.AsNoTracking() on item.UserId equals owner.Id
                     where item.Shared && item.UserId != me && readable.Contains(item.Db)
                     orderby item.Db, item.Name
                     select new { item, owner.Email }).Take(MaxPerUser).ToListAsync(ct);
        return Results.Ok(own.Select(item => ToDto(item, true, null))
            .Concat(shared.Select(row => ToDto(row.item, false, row.Email))).ToArray());
    }

    public static async Task<IResult> Create(
        SavedQueryRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var errors = Validate(request);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        if (await db.DbAccessSavedQueries.CountAsync(item => item.UserId == me, ct) >= MaxPerUser)
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_saved_query_limit",
                $"At most {MaxPerUser} saved queries per person; delete some first.");
        var name = request.Name!.Trim();
        var dbName = request.Db!.Trim();
        if (await db.DbAccessSavedQueries.AnyAsync(item => item.UserId == me && item.Db == dbName && item.Name == name, ct))
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_saved_query_exists",
                "A saved query with this name already exists for this database.");
        var now = clock.GetUtcNow().UtcDateTime;
        var item = new DbAccessSavedQuery
        {
            Id = Guid.NewGuid(), UserId = me, Db = dbName, Name = name, Sql = request.Sql!, CreatedAt = now, UpdatedAt = now,
        };
        db.DbAccessSavedQueries.Add(item);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/admin/db-access/saved-queries/{item.Id:D}", ToDto(item, true, null));
    }

    public static async Task<IResult> Update(
        Guid id, SavedQueryRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var errors = Validate(request);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        // Someone else's query looks like a missing one.
        var item = await db.DbAccessSavedQueries.FirstOrDefaultAsync(row => row.Id == id && row.UserId == me, ct);
        if (item is null)
            return Results.NotFound();
        var name = request.Name!.Trim();
        var dbName = request.Db!.Trim();
        if (await db.DbAccessSavedQueries.AnyAsync(row => row.UserId == me && row.Db == dbName && row.Name == name && row.Id != id, ct))
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_saved_query_exists",
                "A saved query with this name already exists for this database.");
        item.Db = dbName;
        item.Name = name;
        item.Sql = request.Sql!;
        item.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToDto(item, true, null));
    }

    public static async Task<IResult> Delete(Guid id, HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var deleted = await db.DbAccessSavedQueries.Where(row => row.Id == id && row.UserId == me).ExecuteDeleteAsync(ct);
        return deleted == 1 ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>Owner only; sharing needs membership of openship-db-readers or an approver group. Audited (not the text).</summary>
    public static async Task<IResult> Share(
        Guid id, ShareRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var item = await db.DbAccessSavedQueries.FirstOrDefaultAsync(row => row.Id == id && row.UserId == me, ct);
        if (item is null)
            return Results.NotFound();
        if (request.Shared)
        {
            var groups = await DbAccessEndpoints.GroupKeysAsync(db, me, ct);
            if (!groups.Any(key => key == DbAccessPolicy.ReaderGroup || key == DbAccessPolicy.DefaultApproverGroup ||
                                   key.StartsWith(DbAccessPolicy.ApproverGroupPrefix, StringComparison.Ordinal)))
                return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_share_forbidden",
                    "Only members of openship-db-readers or an approver group can share queries.");
        }
        if (item.Shared == request.Shared)
            return Results.Ok(ToDto(item, true, null));
        var before = System.Text.Json.JsonSerializer.Serialize(new { item.Id, item.Db, item.Name, item.Shared });
        item.Shared = request.Shared;
        item.SharedAt = request.Shared ? clock.GetUtcNow().UtcDateTime : null;
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http,
            request.Shared ? "DB_ACCESS_SAVED_QUERY_SHARE" : "DB_ACCESS_SAVED_QUERY_UNSHARE", "DbAccessSavedQuery", id.ToString("D"),
            request.Shared
                ? $"Saved query '{item.Name}' on {item.Db} shared with active grant holders of that database (full text)."
                : $"Saved query '{item.Name}' on {item.Db} no longer shared.",
            before, System.Text.Json.JsonSerializer.Serialize(new { item.Id, item.Db, item.Name, item.Shared }), ct);
        return Results.Ok(ToDto(item, true, null));
    }

    private static Dictionary<string, string[]> Validate(SavedQueryRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (!DbAccessPolicy.IsValidDbName(request.Db?.Trim()))
            errors["db"] = ["A valid database name is required."];
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 128)
            errors["name"] = ["A name of 1-128 characters is required."];
        if (string.IsNullOrWhiteSpace(request.Sql) || request.Sql.Length > MaxSqlLength)
            errors["sql"] = [$"SQL of 1-{MaxSqlLength} characters is required."];
        return errors;
    }

    private static SavedQueryDto ToDto(DbAccessSavedQuery item, bool mine, string? ownerEmail) => new(
        item.Id, item.Db, item.Name, item.Sql,
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc), DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc),
        item.Shared, mine, ownerEmail);
}
