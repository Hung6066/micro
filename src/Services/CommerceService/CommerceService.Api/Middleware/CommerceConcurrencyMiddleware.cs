using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Api.Middleware;

/// <summary>
/// A save that lost an optimistic-concurrency check (stale <c>If-Match</c>, or another write to the same row
/// between read and save) answers <c>409 concurrency_conflict</c>: the client reloads and tries again.
/// </summary>
public sealed class CommerceConcurrencyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (DbUpdateConcurrencyException) when (!context.Response.HasStarted)
        {
            context.Response.Clear();
            await Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    detail: "The record was changed by someone else. Reload it and try again.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "concurrency_conflict" })
                .ExecuteAsync(context);
        }
    }
}
