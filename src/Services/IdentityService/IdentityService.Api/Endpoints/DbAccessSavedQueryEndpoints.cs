using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Saved queries of the SQL console (design section 17): per person and database, visible to that person only.
/// The text can hold literals, so it is never shown to anyone else and never logged.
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
    }

    public sealed record SavedQueryRequest(string? Db, string? Name, string? Sql);

    public sealed record SavedQueryDto(Guid Id, string Db, string Name, string Sql, DateTime CreatedAt, DateTime UpdatedAt);

    public static async Task<IResult> List(string? db, HttpContext http, IdentityDbContext context, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var query = context.DbAccessSavedQueries.AsNoTracking().Where(item => item.UserId == me);
        if (!string.IsNullOrWhiteSpace(db))
            query = query.Where(item => item.Db == db);
        var rows = await query.OrderBy(item => item.Db).ThenBy(item => item.Name).Take(MaxPerUser).ToListAsync(ct);
        return Results.Ok(rows.Select(ToDto).ToArray());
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
        return Results.Created($"/api/v1/admin/db-access/saved-queries/{item.Id:D}", ToDto(item));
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
        return Results.Ok(ToDto(item));
    }

    public static async Task<IResult> Delete(Guid id, HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (DbAccessEndpoints.CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var deleted = await db.DbAccessSavedQueries.Where(row => row.Id == id && row.UserId == me).ExecuteDeleteAsync(ct);
        return deleted == 1 ? Results.NoContent() : Results.NotFound();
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

    private static SavedQueryDto ToDto(DbAccessSavedQuery item) => new(
        item.Id, item.Db, item.Name, item.Sql,
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc), DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc));
}
