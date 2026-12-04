using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Plan 2.6: optimistic concurrency at the HTTP boundary of every Manufacturing route.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Target record: the last <c>{id:guid}</c> route value whose preceding segment is one of
/// <see cref="ManufacturingConcurrency.Resources"/> (e.g. <c>/purchase-orders/{id}/status</c>,
/// <c>/machines/{m}/maintenance-work-orders/{id}/complete</c>).</item>
/// <item>A write (non GET/HEAD/OPTIONS) to a target with <c>If-Match: "&lt;rowVersion&gt;"</c> is
/// compared with the stored version first; a different version returns 409 problem+json with
/// <c>errorCode = concurrency_conflict</c>, the current <c>rowVersion</c> and its <c>ETag</c>.
/// No <c>If-Match</c> (or <c>*</c>) keeps the previous behaviour.</item>
/// <item>Any <see cref="DbUpdateConcurrencyException"/> from a handler (a write that lost the race
/// after the pre-check) is returned as the same 409.</item>
/// <item>A 2xx response whose body is a single <see cref="IManufacturingRowVersioned"/> record gets
/// an <c>ETag</c> header with its <c>rowVersion</c>.</item>
/// </list>
/// Registered first on the Manufacturing group so a rejected precondition never reserves an
/// idempotency key.
/// </remarks>
internal sealed class ManufacturingConcurrencyFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var method = httpContext.Request.Method;
        var isWrite = !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method));
        if (isWrite)
        {
            var precondition = await CheckIfMatchAsync(httpContext);
            if (precondition is not null)
                return precondition;
        }

        object? result;
        try
        {
            result = await next(context);
        }
        catch (DbUpdateConcurrencyException)
        {
            ManufacturingMetrics.RecordConcurrencyConflict("save");
            return ConcurrencyConflict(currentRowVersion: null);
        }

        ApplyETag(httpContext, result);
        return result;
    }

    private static async Task<IResult?> CheckIfMatchAsync(HttpContext httpContext)
    {
        var ifMatch = httpContext.Request.Headers.IfMatch;
        if (ifMatch.Count == 0)
            return null;
        var raw = ifMatch.ToString().Trim();
        if (raw.Length == 0 || raw == "*")
            return null;
        if (ResolveTarget(httpContext) is not { } target)
            return null;
        var (entityType, id) = target;
        if (!ManufacturingConcurrency.TryParseIfMatch(raw, out var expected))
            return ManufacturingEndpointHelpers.ManufacturingProblem(StatusCodes.Status400BadRequest, "invalid_if_match");

        var tenantKey = ManufacturingEndpointHelpers.TenantClaim(httpContext);
        if (string.IsNullOrWhiteSpace(tenantKey))
            return null; // The endpoint itself rejects a request without a tenant.

        var store = httpContext.RequestServices.GetRequiredService<ManufacturingRowVersionStore>();
        var current = await store.GetRowVersionAsync(entityType, id, tenantKey, httpContext.RequestAborted);
        if (current is null)
            return null; // Not found in this tenant: the endpoint returns its own 404.
        if (current.Value != expected)
        {
            ManufacturingMetrics.RecordConcurrencyConflict("if_match");
            return ConcurrencyConflict(current.Value, httpContext);
        }

        ManufacturingConcurrency.Expect(httpContext, entityType, id, expected);
        return null;
    }

    private static (Type EntityType, Guid Id)? ResolveTarget(HttpContext httpContext)
    {
        if (httpContext.GetEndpoint() is not RouteEndpoint endpoint)
            return null;

        (Type, Guid)? target = null;
        string? previousLiteral = null;
        foreach (var segment in endpoint.RoutePattern.PathSegments)
        {
            if (segment.IsSimple && segment.Parts[0] is RoutePatternLiteralPart literal)
            {
                previousLiteral = literal.Content;
                continue;
            }

            if (segment.IsSimple && segment.Parts[0] is RoutePatternParameterPart parameter &&
                previousLiteral is not null &&
                ManufacturingConcurrency.Resources.TryGetValue(previousLiteral, out var entityType) &&
                Guid.TryParse(httpContext.Request.RouteValues[parameter.Name]?.ToString(), out var id))
                target = (entityType, id);
            previousLiteral = null;
        }

        return target;
    }

    private static IResult ConcurrencyConflict(uint? currentRowVersion, HttpContext? httpContext = null)
    {
        var extensions = new Dictionary<string, object?> { ["errorCode"] = ManufacturingErrorCodes.ConcurrencyConflict };
        if (currentRowVersion is uint current)
        {
            extensions["rowVersion"] = ManufacturingConcurrency.Format(current);
            if (httpContext is not null)
                httpContext.Response.Headers.ETag = ManufacturingConcurrency.ToETag(current);
        }

        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "The record was changed by someone else. Reload it and try again.",
            extensions: extensions);
    }

    private static void ApplyETag(HttpContext httpContext, object? result)
    {
        var value = result switch
        {
            IValueHttpResult valueResult => valueResult.Value,
            IResult => null,
            _ => result,
        };
        if (value is not IManufacturingRowVersioned { RowVersion: { Length: > 0 } rowVersion })
            return;
        var statusCode = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        if (statusCode is < 200 or > 299)
            return;
        httpContext.Response.Headers.ETag = $"\"{rowVersion}\"";
    }
}
