using System.Text;
using System.Text.Json;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Snippets (saved queries) of the SQL console, design 17 and 18.1. Each belongs to one person and one database
/// and is <c>private</c> (default) or <c>team</c>. A team snippet is visible, read-only and with its full SQL text
/// (literals included, as the user chose; never results), only to people who hold an active grant on that database
/// right now, and only someone holding such a grant can make a snippet team. Favorites are per person. Every create,
/// update, delete and visibility change is audited, without the SQL text.
/// </summary>
public static class DbAccessSavedQueryEndpoints
{
    public const int MaxPerUser = 200;
    public const int MaxTeamPerDb = 1000;
    /// <summary>64 KB per snippet (UTF-8 bytes), design 18.1.</summary>
    public const int MaxSqlBytes = 64 * 1024;
    public const int MaxFolderLength = 64;
    public const string VisibilityPrivate = "private";
    public const string VisibilityTeam = "team";
    private const string ResourceType = "DbAccessSavedQuery";

    public static void MapDbAccessSavedQueryEndpoints(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("/db-access/saved-queries").RequireOperatorPortal();
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
        group.MapPost("/{id:guid}/visibility", SetVisibility);
        // Kept for the console build that sends {shared: bool}.
        group.MapPost("/{id:guid}/share", Share);
        group.MapPut("/{id:guid}/favorite", (Guid id, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct) =>
            SetFavoriteAsync(id, true, http, db, clock, ct));
        group.MapDelete("/{id:guid}/favorite", (Guid id, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct) =>
            SetFavoriteAsync(id, false, http, db, clock, ct));
    }

    public sealed record ShareRequest(bool Shared);

    public sealed record VisibilityRequest(string? Visibility);

    public sealed record SavedQueryRequest(string? Db, string? Name, string? Sql, string? Folder = null);

    /// <param name="Mine">False for a team snippet someone else owns (read-only).</param>
    public sealed record SavedQueryDto(
        Guid Id, string Db, string Name, string Sql, DateTime CreatedAt, DateTime UpdatedAt, bool Shared, bool Mine, string? OwnerEmail,
        string Visibility, string? Folder, bool Favorite);

    private static Task<List<string>> ActiveGrantDbsAsync(IdentityDbContext db, Guid userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db.DbAccessGrants.AsNoTracking()
            .Where(item => item.RequestedBy == userId && item.Status == DbAccessGrant.StatusActive && item.ExpiresAt > now)
            .Select(item => item.DbName).Distinct().ToListAsync(ct);
    }

    public static async Task<IResult> List(string? db, HttpContext http, IdentityDbContext context, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var query = context.DbAccessSavedQueries.AsNoTracking().Where(item => item.UserId == me);
        if (!string.IsNullOrWhiteSpace(db))
            query = query.Where(item => item.Db == db);
        var own = await query.OrderBy(item => item.Db).ThenBy(item => item.Folder).ThenBy(item => item.Name).Take(MaxPerUser).ToListAsync(ct);

        // Team snippets of others: only for databases the caller holds an active grant on right now.
        var readable = await ActiveGrantDbsAsync(context, me, ct);
        if (!string.IsNullOrWhiteSpace(db))
            readable = readable.Where(name => name == db).ToList();
        var team = readable.Count == 0
            ? []
            : await (from item in context.DbAccessSavedQueries.AsNoTracking()
                     join owner in context.Users.AsNoTracking() on item.UserId equals owner.Id
                     where item.Shared && item.UserId != me && readable.Contains(item.Db)
                     orderby item.Db, item.Folder, item.Name
                     select new { item, owner.Email }).Take(MaxTeamPerDb).ToListAsync(ct);
        var ids = own.Select(item => item.Id).Concat(team.Select(row => row.item.Id)).ToArray();
        var favorites = (await context.DbAccessSnippetFavorites.AsNoTracking()
            .Where(item => item.UserId == me && ids.Contains(item.SavedQueryId))
            .Select(item => item.SavedQueryId).ToListAsync(ct)).ToHashSet();
        return Results.Ok(own.Select(item => ToDto(item, true, null, favorites.Contains(item.Id)))
            .Concat(team.Select(row => ToDto(row.item, false, row.Email, favorites.Contains(row.item.Id)))).ToArray());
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
                $"At most {MaxPerUser} snippets per person; delete some first.");
        var name = request.Name!.Trim();
        var dbName = request.Db!.Trim();
        if (await db.DbAccessSavedQueries.AnyAsync(item => item.UserId == me && item.Db == dbName && item.Name == name, ct))
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_saved_query_exists",
                "A snippet with this name already exists for this database.");
        var now = clock.GetUtcNow().UtcDateTime;
        var item = new DbAccessSavedQuery
        {
            Id = Guid.NewGuid(), UserId = me, Db = dbName, Name = name, Sql = request.Sql!, Folder = Folder(request.Folder),
            CreatedAt = now, UpdatedAt = now,
        };
        db.DbAccessSavedQueries.Add(item);
        await db.SaveChangesAsync(ct);
        await AuditAsync(db, http, "DB_ACCESS_SAVED_QUERY_CREATE", item, null, $"Snippet '{item.Name}' created on {item.Db}.", ct);
        return Results.Created($"/api/v1/admin/db-access/saved-queries/{item.Id:D}", ToDto(item, true, null, false));
    }

    public static async Task<IResult> Update(
        Guid id, SavedQueryRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var errors = Validate(request);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        // Someone else's snippet looks like a missing one.
        var item = await db.DbAccessSavedQueries.FirstOrDefaultAsync(row => row.Id == id && row.UserId == me, ct);
        if (item is null)
            return Results.NotFound();
        var name = request.Name!.Trim();
        var dbName = request.Db!.Trim();
        if (await db.DbAccessSavedQueries.AnyAsync(row => row.UserId == me && row.Db == dbName && row.Name == name && row.Id != id, ct))
            return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_saved_query_exists",
                "A snippet with this name already exists for this database.");
        // A team snippet moved to another database needs a grant there too.
        if (item.Shared && dbName != item.Db && !(await ActiveGrantDbsAsync(db, me, ct)).Contains(dbName))
            return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_share_forbidden",
                "A team snippet can only move to a database you hold an active grant on.");
        var before = Snapshot(item);
        item.Db = dbName;
        item.Name = name;
        item.Sql = request.Sql!;
        item.Folder = Folder(request.Folder);
        item.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await AuditAsync(db, http, "DB_ACCESS_SAVED_QUERY_UPDATE", item, before, $"Snippet '{item.Name}' on {item.Db} changed.", ct);
        var favorite = await db.DbAccessSnippetFavorites.AnyAsync(row => row.UserId == me && row.SavedQueryId == id, ct);
        return Results.Ok(ToDto(item, true, null, favorite));
    }

    public static async Task<IResult> Delete(Guid id, HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var item = await db.DbAccessSavedQueries.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id && row.UserId == me, ct);
        if (item is null)
            return Results.NotFound();
        await db.DbAccessSnippetFavorites.Where(row => row.SavedQueryId == id).ExecuteDeleteAsync(ct);
        await db.DbAccessSavedQueries.Where(row => row.Id == id && row.UserId == me).ExecuteDeleteAsync(ct);
        await AuditAsync(db, http, "DB_ACCESS_SAVED_QUERY_DELETE", null, Snapshot(item), $"Snippet '{item.Name}' on {item.Db} deleted.", ct, id);
        return Results.NoContent();
    }

    public static Task<IResult> Share(
        Guid id, ShareRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct) =>
        SetVisibility(id, new VisibilityRequest(request.Shared ? VisibilityTeam : VisibilityPrivate), http, db, clock, ct);

    /// <summary>Owner only. Making a snippet team needs an active grant on its database and stays within 1 000 per database.</summary>
    public static async Task<IResult> SetVisibility(
        Guid id, VisibilityRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        if (request.Visibility is not (VisibilityPrivate or VisibilityTeam))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["visibility"] = ["Use private or team."] });
        var item = await db.DbAccessSavedQueries.FirstOrDefaultAsync(row => row.Id == id && row.UserId == me, ct);
        if (item is null)
            return Results.NotFound();
        var team = request.Visibility == VisibilityTeam;
        if (team && !item.Shared)
        {
            if (!(await ActiveGrantDbsAsync(db, me, ct)).Contains(item.Db))
                return DbAccessEndpoints.Problem(StatusCodes.Status403Forbidden, "db_access_share_forbidden",
                    "Only someone holding an active grant on this database can share a snippet with its team.");
            if (await db.DbAccessSavedQueries.CountAsync(row => row.Db == item.Db && row.Shared, ct) >= MaxTeamPerDb)
                return DbAccessEndpoints.Problem(StatusCodes.Status409Conflict, "db_access_team_snippet_limit",
                    $"This database already has {MaxTeamPerDb} team snippets.");
        }
        var favorite = await db.DbAccessSnippetFavorites.AnyAsync(row => row.UserId == me && row.SavedQueryId == id, ct);
        if (item.Shared == team)
            return Results.Ok(ToDto(item, true, null, favorite));
        var before = Snapshot(item);
        item.Shared = team;
        item.SharedAt = team ? clock.GetUtcNow().UtcDateTime : null;
        await db.SaveChangesAsync(ct);
        await AuditAsync(db, http, team ? "DB_ACCESS_SAVED_QUERY_SHARE" : "DB_ACCESS_SAVED_QUERY_UNSHARE", item, before,
            team
                ? $"Snippet '{item.Name}' on {item.Db} shared with active grant holders of that database (full text)."
                : $"Snippet '{item.Name}' on {item.Db} made private.", ct);
        return Results.Ok(ToDto(item, true, null, favorite));
    }

    /// <summary>Favorite one's own snippet or a team snippet one can see; favorites are private to the person.</summary>
    public static async Task<IResult> SetFavoriteAsync(
        Guid id, bool favorite, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var item = await db.DbAccessSavedQueries.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, ct);
        var visible = item is not null &&
                      (item.UserId == me || (item.Shared && (await ActiveGrantDbsAsync(db, me, ct)).Contains(item.Db)));
        if (!visible)
            return Results.NotFound();
        var existing = await db.DbAccessSnippetFavorites.FirstOrDefaultAsync(row => row.UserId == me && row.SavedQueryId == id, ct);
        if (favorite && existing is null)
        {
            db.DbAccessSnippetFavorites.Add(new DbAccessSnippetFavorite
            {
                Id = Guid.NewGuid(), UserId = me, SavedQueryId = id, CreatedAt = clock.GetUtcNow().UtcDateTime,
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // A double click: the favorite already exists.
            }
        }
        else if (!favorite && existing is not null)
        {
            db.DbAccessSnippetFavorites.Remove(existing);
            await db.SaveChangesAsync(ct);
        }
        return Results.NoContent();
    }

    private static Dictionary<string, string[]> Validate(SavedQueryRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (!DbAccessPolicy.IsValidDbName(request.Db?.Trim()))
            errors["db"] = ["A valid database name is required."];
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 128)
            errors["name"] = ["A name of 1-128 characters is required."];
        if (string.IsNullOrWhiteSpace(request.Sql) || Encoding.UTF8.GetByteCount(request.Sql) > MaxSqlBytes)
            errors["sql"] = [$"SQL of 1 byte to {MaxSqlBytes / 1024} KB is required."];
        if (request.Folder is { } folder && folder.Trim().Length > MaxFolderLength)
            errors["folder"] = [$"A folder name has at most {MaxFolderLength} characters."];
        return errors;
    }

    private static string? Folder(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Snapshot(DbAccessSavedQuery item) =>
        JsonSerializer.Serialize(new { item.Id, item.Db, item.Name, item.Folder, Visibility = item.Shared ? VisibilityTeam : VisibilityPrivate });

    /// <summary>Audit without the SQL text (it can hold literals).</summary>
    private static Task AuditAsync(
        IdentityDbContext db, HttpContext http, string action, DbAccessSavedQuery? after, string? before, string reason,
        CancellationToken ct, Guid? id = null) =>
        AdminAudit.LogAuthorizationChangeAsync(db, http, action, ResourceType, (after?.Id ?? id ?? Guid.Empty).ToString("D"), reason,
            before, after is null ? null : Snapshot(after), ct);

    private static SavedQueryDto ToDto(DbAccessSavedQuery item, bool mine, string? ownerEmail, bool favorite) => new(
        item.Id, item.Db, item.Name, item.Sql,
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc), DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc),
        item.Shared, mine, ownerEmail, item.Shared ? VisibilityTeam : VisibilityPrivate, item.Folder, favorite);
}
