using System.Text;
using His.Hope.Contracts.Pagination;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.Persistence.Querying;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Authorization;
using static ManufacturingEndpointHelpers;

/// <summary>
/// HTTP contract of the paged operator lists (plan 2.5) and their CSV exports (plan 2.4).
///
/// <para><b>Paging.</b> Every list accepts <c>page</c>, <c>pageSize</c> (default
/// <see cref="HisHopePaginationDefaults.DefaultPageSize"/>, at most <see cref="HisHopePaginationDefaults.MaxPageSize"/>)
/// and <c>q</c> (case-insensitive "contains" search over the list's codes, numbers, SKUs and names)
/// next to its existing filters. When <c>page</c> is present the body is the shared
/// <see cref="PagedResult{T}"/> (<c>items, totalCount, page, pageSize, totalPages, hasNextPage,
/// hasPreviousPage</c>). Without <c>page</c> the body stays the legacy JSON array of the first
/// <c>limit</c> rows, so the current UI keeps working unchanged; with neither <c>page</c> nor
/// <c>q</c> the request still runs the exact legacy store query.</para>
///
/// <para>Why a body envelope rather than an array plus <c>X-Total-Count</c>/<c>Link</c> headers:
/// <see cref="PagedResult{T}"/> is the canonical paging contract of every His.Hope API (the audit
/// trail already returns it), the total travels with the rows it describes (no CORS
/// <c>Access-Control-Expose-Headers</c> needed at the gateway, nothing lost by proxies or the
/// Angular HTTP client's body-only calls), and opting in per request with <c>page</c> keeps old
/// callers on the array. A list that used to read a <c>page</c> parameter for offset paging now
/// answers that parameter with the envelope; no in-repo client sent it.</para>
///
/// <para><b>Export.</b> <c>GET /{list}.csv</c> takes the same filters (not <c>q</c>/paging) and
/// streams at most <see cref="MaxExportRows"/> rows; see <see cref="ExportCsvAsync{T}"/>.</para>
/// </summary>
internal static class ManufacturingListHttp
{
    public const int MaxExportRows = 50_000;
    private const int MaxSearchLength = 100;

    /// <summary>Normalizes the paging parameters. Legacy (no <c>page</c>) reads <c>limit</c> rows, clamped to <paramref name="legacyMax"/>.</summary>
    public static ManufacturingListQuery Query(int? page, int? pageSize, int? limit, string? q, int legacyDefault, int legacyMax = HisHopePaginationDefaults.MaxPageSize)
    {
        var search = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        if (search is { Length: > MaxSearchLength }) search = search[..MaxSearchLength];
        return page is null
            ? new ManufacturingListQuery(false, HisHopePaginationDefaults.FirstPage, Math.Clamp(limit ?? legacyDefault, 1, legacyMax), search)
            : new ManufacturingListQuery(
                true,
                Math.Clamp(page.Value, HisHopePaginationDefaults.FirstPage, PaginationDefaults.MaxPageNumber),
                Math.Clamp(pageSize ?? HisHopePaginationDefaults.DefaultPageSize, 1, HisHopePaginationDefaults.MaxPageSize),
                search);
    }

    /// <summary>True when the request is a plain legacy call (no <c>page</c>, no <c>q</c>) that must keep the old store query.</summary>
    public static bool IsLegacy(int? page, string? q) => page is null && string.IsNullOrWhiteSpace(q);

    /// <summary>The envelope when paged, otherwise the legacy array.</summary>
    public static IResult Respond<T>(PagedResult<T> result, ManufacturingListQuery query) =>
        query.Paged ? Results.Ok(result) : Results.Ok(result.Items);

    /// <summary>
    /// Requires at least one of <paramref name="permissionCodes"/>. ASP.NET Core policies AND their
    /// requirements, so "inventory.manage OR quality.inspect" is evaluated here by asking the
    /// authorization service for each existing <c>Permission:{code}</c> policy in turn: the normal
    /// permission handler (claims, OpenFGA canary, decision log) decides each one, and the first
    /// success lets the request through; none gives 403.
    /// </summary>
    public static RouteHandlerBuilder RequireAnyPermission(this RouteHandlerBuilder builder, params string[] permissionCodes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(permissionCodes.Length);
        // The metadata lets ManufacturingWritePermissions check a write route's "any of" decision.
        builder.WithMetadata(new ManufacturingAnyPermissionMetadata(permissionCodes));
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var authorization = context.HttpContext.RequestServices.GetRequiredService<IAuthorizationService>();
            foreach (var code in permissionCodes)
            {
                if ((await authorization.AuthorizeAsync(context.HttpContext.User, AuthorizationPolicyNames.Permission(code))).Succeeded)
                    return await next(context);
            }

            return Results.Forbid();
        });
    }

    /// <summary>One exported column: header text and the cell (string, or a <see cref="ManufacturingCsv.Raw"/> number/time).</summary>
    public sealed record Column<T>(string Header, Func<T, object?> Cell);

    /// <summary>
    /// Streams a list as CSV: UTF-8 BOM, CRLF, a header block (title, tenant, the signed-in user,
    /// UTC time, each filter used, row count) then the column headers and up to
    /// <see cref="MaxExportRows"/> rows read in chunks. Before streaming it records an "Export"
    /// row in the audit trail (who, which list, filters, row count), so a refused or failed audit
    /// write means no file.
    /// </summary>
    public static async Task<IResult> ExportCsvAsync<T>(
        HttpContext context,
        IManufacturingAuditTrailStore audit,
        string list,
        string title,
        IReadOnlyDictionary<string, string> filters,
        IReadOnlyList<Column<T>> columns,
        Func<string, CancellationToken, Task<int>> countAsync,
        Func<string, int, CancellationToken, IAsyncEnumerable<T>> rows)
    {
        var tenantKey = TenantClaim(context);
        if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
        var actor = ManufacturingActorIdentityFilter.ResolveActor(context.User);
        if (string.IsNullOrWhiteSpace(actor)) return ManufacturingProblem(StatusCodes.Status401Unauthorized, "export_actor_required");

        var cancellationToken = context.RequestAborted;
        var total = await countAsync(tenantKey, cancellationToken);
        var rowCount = Math.Min(total, MaxExportRows);
        var truncated = total > MaxExportRows;
        await audit.RecordExportAsync(tenantKey, actor, new ManufacturingExportAuditEntry(list, "csv", filters, rowCount, truncated), cancellationToken);

        var generatedAt = DateTimeOffset.UtcNow;
        var fileName = $"{list}-{ManufacturingCsv.SafeFileNamePart(tenantKey)}-{generatedAt.UtcDateTime:yyyyMMddHHmmss}.csv";
        return Results.Stream(async body =>
        {
            await body.WriteAsync(ManufacturingCsv.Preamble, cancellationToken);
            await using var writer = new StreamWriter(body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 16 * 1024, leaveOpen: true);
            await writer.WriteAsync(ManufacturingCsv.Line(title));
            await writer.WriteAsync(ManufacturingCsv.Line("Đơn vị (Tenant)", tenantKey));
            await writer.WriteAsync(ManufacturingCsv.Line("Người xuất (Generated by)", actor));
            await writer.WriteAsync(ManufacturingCsv.Line("Thời điểm xuất UTC (Generated at)", ManufacturingCsv.Time(generatedAt)));
            if (filters.Count == 0)
                await writer.WriteAsync(ManufacturingCsv.Line("Bộ lọc (Filters)", "(không có / none)"));
            foreach (var (name, value) in filters.OrderBy(x => x.Key, StringComparer.Ordinal))
                await writer.WriteAsync(ManufacturingCsv.Line($"Bộ lọc (Filter) {name}", value));
            await writer.WriteAsync(ManufacturingCsv.Line("Số dòng (Rows)", ManufacturingCsv.Count(rowCount)));
            if (truncated)
                await writer.WriteAsync(ManufacturingCsv.Line("Đã cắt bớt (Truncated)", $"Chỉ xuất {MaxExportRows} dòng đầu trên tổng {total} (first {MaxExportRows} of {total} rows); hãy lọc hẹp hơn (narrow the filters)"));
            await writer.WriteAsync(ManufacturingCsv.LineEnd);
            await writer.WriteAsync(ManufacturingCsv.Line(columns.Select(column => (object?)column.Header)));
            await foreach (var row in rows(tenantKey, MaxExportRows, cancellationToken))
                await writer.WriteAsync(ManufacturingCsv.Line(columns.Select(column => column.Cell(row))));
            await writer.FlushAsync(cancellationToken);
        }, "text/csv; charset=utf-8", fileName);
    }

    /// <summary>The filters a request actually used, for the CSV header and the audit row.</summary>
    public static IReadOnlyDictionary<string, string> Filters(params (string Name, object? Value)[] values)
    {
        var used = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            var text = value switch
            {
                null => null,
                string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
                bool b => b ? "true" : "false",
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            };
            if (text is not null) used[name] = text;
        }
        return used;
    }
}

/// <summary>Endpoint metadata: the route accepts any one of <paramref name="PermissionCodes"/> (see <see cref="ManufacturingListHttp.RequireAnyPermission"/>).</summary>
internal sealed record ManufacturingAnyPermissionMetadata(IReadOnlyList<string> PermissionCodes);
