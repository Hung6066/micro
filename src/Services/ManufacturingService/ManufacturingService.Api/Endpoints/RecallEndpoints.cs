using His.Hope.Authorization;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.Persistence.Querying;
using His.Hope.SharedKernel.Authorization;
using static ManufacturingEndpointHelpers;

/// <summary>
/// Recall report and mock recall drills (enterprise readiness plan item 2.3). Reading needs
/// manufacturing.quality.inspect; starting and completing a drill needs manufacturing.quality.approve
/// (declared in <see cref="ManufacturingWritePermissions"/>). "Who" always comes from the signed-in user.
/// </summary>
internal static class RecallEndpoints
{
    public static RouteGroupBuilder MapRecallEndpoints(this RouteGroupBuilder api)
    {
        var inspect = AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.QualityInspect);

        api.MapGet("/lots/{lotId:guid}/recall-report", async (Guid lotId, HttpContext context, IManufacturingRecallStore store) =>
        {
            var (tenantKey, actor, denied) = ResolveCaller(context);
            if (denied is not null) return denied;
            var report = await store.GetRecallReportAsync(lotId, tenantKey!, actor!, context.RequestAborted);
            return report is null ? ManufacturingProblem(StatusCodes.Status404NotFound, ManufacturingErrorCodes.LotNotFound) : Results.Ok(report);
        }).RequireAuthorization(inspect);

        api.MapGet("/lots/{lotId:guid}/recall-report.csv", async (Guid lotId, HttpContext context, IManufacturingRecallStore store) =>
        {
            var (tenantKey, actor, denied) = ResolveCaller(context);
            if (denied is not null) return denied;
            var report = await store.GetRecallReportAsync(lotId, tenantKey!, actor!, context.RequestAborted);
            if (report is null) return ManufacturingProblem(StatusCodes.Status404NotFound, ManufacturingErrorCodes.LotNotFound);
            return Results.File(RecallReportCsv.Write(report), "text/csv; charset=utf-8", RecallReportCsv.FileName(report));
        }).RequireAuthorization(inspect);

        api.MapGet("/recall-drills", async (Guid? lotId, string? status, int? limit, int? page, HttpContext context, IManufacturingRecallStore store) =>
        {
            var tenantKey = TenantClaim(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            return Results.Ok(await store.GetRecallDrillsAsync(tenantKey, lotId, status,
                limit ?? HisHopePaginationDefaults.DefaultPageSize, page ?? HisHopePaginationDefaults.FirstPage, context.RequestAborted));
        }).RequireAuthorization(inspect);

        api.MapGet("/recall-drills/{drillId:guid}", async (Guid drillId, HttpContext context, IManufacturingRecallStore store) =>
        {
            var tenantKey = TenantClaim(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var drill = await store.GetRecallDrillAsync(drillId, tenantKey, context.RequestAborted);
            return drill is null ? ManufacturingProblem(StatusCodes.Status404NotFound, "recall_drill_not_found") : Results.Ok(drill);
        }).RequireAuthorization(inspect);

        api.MapPost("/recall-drills", async (StartRecallDrillRequest request, HttpContext context, IManufacturingRecallStore store) =>
        {
            var (tenantKey, actor, denied) = ResolveCaller(context);
            if (denied is not null) return denied;
            var result = await store.StartRecallDrillAsync(tenantKey!, actor!, request, context.RequestAborted);
            return result.Error switch
            {
                null => Results.Created($"/api/v1/manufacturing/recall-drills/{result.Drill!.Id}", result.Drill),
                ManufacturingErrorCodes.LotNotFound => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error),
                _ => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error),
            };
        });

        api.MapPost("/recall-drills/{drillId:guid}/complete", async (Guid drillId, CompleteRecallDrillRequest request, HttpContext context, IManufacturingRecallStore store) =>
        {
            var (tenantKey, actor, denied) = ResolveCaller(context);
            if (denied is not null) return denied;
            var result = await store.CompleteRecallDrillAsync(drillId, tenantKey!, actor!, request, context.RequestAborted);
            return result.Error switch
            {
                null => Results.Ok(result.Drill),
                "recall_drill_not_found" => ManufacturingProblem(StatusCodes.Status404NotFound, result.Error),
                "recall_drill_already_completed" => ManufacturingProblem(StatusCodes.Status409Conflict, result.Error),
                _ => ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error),
            };
        });

        return api;
    }

    /// <summary>The tenant and the signed-in user, or the response to send when either is missing.</summary>
    private static (string? TenantKey, string? Actor, IResult? Denied) ResolveCaller(HttpContext context)
    {
        var tenantKey = TenantClaim(context);
        if (string.IsNullOrWhiteSpace(tenantKey)) return (null, null, Results.Forbid());
        var actor = ManufacturingActorIdentityFilter.ResolveActor(context.User);
        return string.IsNullOrWhiteSpace(actor)
            ? (null, null, ManufacturingProblem(StatusCodes.Status401Unauthorized, "recall_actor_required"))
            : (tenantKey, actor, null);
    }
}
