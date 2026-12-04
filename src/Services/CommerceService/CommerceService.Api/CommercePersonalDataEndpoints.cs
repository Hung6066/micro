using His.Hope.Authorization;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

public sealed record PersonalDataErasureRequest(string Reason);

/// <summary>
/// Decree 13/2023 requests: a buyer downloads what Commerce holds about them; an operator exports it on their behalf
/// or erases it (profile anonymised, carts, notifications and company memberships removed; orders and quotes kept as
/// accounting records). Erasure needs a written reason and is in the audit trail.
/// </summary>
internal static class CommercePersonalDataEndpoints
{
    public static void MapCommercePersonalDataEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/me/personal-data", async (HttpContext context) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            if (context.RequestServices.GetService<CommercePersonalData>() is not { } data) return Unavailable();
            return Download(await data.ExportAsync(tenantKey, userId, context.RequestAborted), userId);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceProfileManage);

        commerce.MapGet("/admin/customers/{userId}/personal-data", async (string userId, HttpContext context) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId) || userId.Length > 200) return Results.Forbid();
            if (context.RequestServices.GetService<CommercePersonalData>() is not { } data) return Unavailable();
            return Download(await data.ExportAsync(tenantKey, userId.Trim(), context.RequestAborted), userId.Trim());
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);

        commerce.MapPost("/admin/customers/{userId}/erase", async (string userId, HttpContext context, PersonalDataErasureRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId) || userId.Length > 200) return Results.Forbid();
            var reason = (request.Reason ?? "").Trim();
            if (reason.Length is < 5 or > 500)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["A reason of 5 to 500 characters is required."] });
            if (context.RequestServices.GetService<CommercePersonalData>() is not { } data) return Unavailable();
            var result = await data.EraseAsync(tenantKey, userId.Trim(), reason, context.RequestAborted);
            context.RequestServices.GetService<CommerceBuyerContextResolver>()?.Forget(tenantKey, userId.Trim());
            return Results.Ok(result);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceCustomersManage);
    }

    private static IResult Download(CommercePersonalDataExport export, string userId) =>
        new DownloadResult(Results.Json(export, contentType: "application/json; charset=utf-8"), $"commerce-personal-data-{SafeName(userId)}.json");

    private static string SafeName(string value) => new(value.Where(char.IsLetterOrDigit).Take(40).ToArray());

    private static IResult Unavailable() => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["errorCode"] = "personal_data_needs_database" });

    /// <summary>JSON with Content-Disposition: attachment, so a browser saves it as a file.</summary>
    private sealed class DownloadResult(IResult inner, string fileName) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
            httpContext.Response.Headers.CacheControl = "no-store";
            return inner.ExecuteAsync(httpContext);
        }
    }
}
