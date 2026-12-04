using System.Text.RegularExpressions;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.SharedKernel.Authorization;
using static ManufacturingEndpointHelpers;
using P = His.Hope.SharedKernel.Authorization.HisHopePermissions.Manufacturing;

/// <summary>
/// Plan 2.3 / 2.4: the operator prints the recall report and the exported lists to PDF through the
/// browser (no server-side PDF library). The page is rendered in the browser, so the server cannot
/// see the print itself; before opening the print dialog the operator posts here, and the endpoint
/// writes the same "Export" audit row as a CSV export (<see cref="IManufacturingAuditTrailStore.RecordExportAsync"/>)
/// with <c>format = "print"</c>: who (from the sign-in, never the body), which list, the filters
/// shown on the printout and the row count. The UI prints only after this call succeeds.
/// Each route needs the same permission as the matching CSV export, declared in
/// <see cref="ManufacturingWritePermissions"/>.
/// </summary>
internal static partial class PrintLogEndpoints
{
    /// <summary>The most rows the operator puts on one printout (it stops fetching pages there).</summary>
    public const int MaxPrintRows = 5_000;
    private const int MaxFilters = 20;
    private const int MaxFilterValueLength = 200;
    public const string InvalidRequest = "print_log_invalid";

    /// <summary>List name (as in <c>GET /{list}.csv</c>) to its print-log route.</summary>
    public static readonly IReadOnlyList<string> Lists =
        ["lots", "production-orders", "production-batches", "quality-inspections", "deviations", "capas", "purchase-orders"];

    public static RouteGroupBuilder MapPrintLogEndpoints(this RouteGroupBuilder api)
    {
        foreach (var list in Lists)
        {
            var route = api.MapPost($"/exports/{list}/print-log", (PrintLogRequest request, HttpContext context, IManufacturingAuditTrailStore audit) =>
                RecordAsync(context, audit, list, request, extraFilters: null));
            // Lots: inventory.manage OR quality.inspect, like lots.csv; the others get their single
            // permission from ManufacturingWritePermissions.Table.
            if (list == "lots") route.RequireAnyPermission(P.InventoryManage, P.QualityInspect);
        }

        api.MapPost("/lots/{lotId:guid}/recall-report/print-log", (Guid lotId, PrintLogRequest request, HttpContext context, IManufacturingAuditTrailStore audit) =>
            RecordAsync(context, audit, "recall-report", request, extraFilters: new Dictionary<string, string> { ["lotId"] = lotId.ToString() }));

        return api;
    }

    private static async Task<IResult> RecordAsync(
        HttpContext context,
        IManufacturingAuditTrailStore audit,
        string list,
        PrintLogRequest? request,
        IReadOnlyDictionary<string, string>? extraFilters)
    {
        var tenantKey = TenantClaim(context);
        if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
        var actor = ManufacturingActorIdentityFilter.ResolveActor(context.User);
        if (string.IsNullOrWhiteSpace(actor)) return ManufacturingProblem(StatusCodes.Status401Unauthorized, "export_actor_required");

        if (request is null || request.RowCount is < 0 or > MaxPrintRows)
            return ManufacturingProblem(StatusCodes.Status400BadRequest, InvalidRequest);
        var filters = NormalizeFilters(request.Filters);
        if (filters is null) return ManufacturingProblem(StatusCodes.Status400BadRequest, InvalidRequest);
        // Route values win over anything the body claims.
        foreach (var (name, value) in extraFilters ?? new Dictionary<string, string>())
            filters[name] = value;

        var entry = new ManufacturingExportAuditEntry(list, "print", filters, request.RowCount, request.Truncated);
        var auditEventId = await audit.RecordExportAsync(tenantKey, actor, entry, context.RequestAborted);
        return Results.Ok(new PrintLogResponse(auditEventId, list, "print", tenantKey, actor, DateTimeOffset.UtcNow, request.RowCount, request.Truncated));
    }

    /// <summary>Trimmed, non-empty filters with safe names and bounded values; null when the body is unacceptable.</summary>
    private static Dictionary<string, string>? NormalizeFilters(IReadOnlyDictionary<string, string?>? filters)
    {
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        if (filters is null) return normalized;
        if (filters.Count > MaxFilters) return null;
        foreach (var (name, value) in filters)
        {
            if (string.IsNullOrWhiteSpace(name) || !FilterName().IsMatch(name)) return null;
            var text = value?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Length > MaxFilterValueLength) return null;
            normalized[name] = text;
        }
        return normalized;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,49}$")]
    private static partial Regex FilterName();
}

/// <param name="Filters">The filters the printed list used (query parameter name to value), e.g. <c>status</c>, <c>q</c>.</param>
/// <param name="RowCount">Rows on the printout (at most <see cref="PrintLogEndpoints.MaxPrintRows"/>).</param>
/// <param name="Truncated">True when the list had more rows than the printout holds.</param>
internal sealed record PrintLogRequest(IReadOnlyDictionary<string, string?>? Filters, int RowCount, bool Truncated);

/// <summary>The audit row written for a print; the UI puts <c>Actor</c> and <c>RecordedAt</c> on the printout.</summary>
internal sealed record PrintLogResponse(Guid AuditEventId, string List, string Format, string TenantKey, string Actor, DateTimeOffset RecordedAt, int RowCount, bool Truncated);
