using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;
using His.Hope.AspNetCore.Authentication;
using His.Hope.SharedKernel.Protocol;

/// <summary>
/// Records who did something from the signed-in user, never from the request body.
/// Manufacturing requests carry "who" fields (Actor, ApprovedBy, RequestedBy ...) that the
/// stores write into status history, approvals and segregation-of-duties checks. A client could
/// put any name there (the operator UI used to send a fixed "operator"), so on every write this
/// filter overwrites those fields with the authenticated user before the handler runs.
/// Fields naming someone else on purpose (for example a CAPA owner or an assignee) are not in the list.
/// </summary>
internal sealed class ManufacturingActorIdentityFilter : IEndpointFilter
{
    /// <summary>Request properties that name the person performing the action.</summary>
    internal static readonly IReadOnlySet<string> ActorPropertyNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Actor",
        "ApprovedBy",
        "RequestedBy",
        "RecordedBy",
        "ReceivedBy",
        "EvaluatedBy",
        "Inspector",
        "Technician",
        "Operator",
        "PerformedBy",
        "CompletedBy",
        "ReviewedBy",
        "SignedBy",
        "AcknowledgedBy",
        "DecidedBy",
        "ReleasedBy",
    };

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> ActorProperties = new();

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!HttpMethods.IsGet(context.HttpContext.Request.Method) && !HttpMethods.IsHead(context.HttpContext.Request.Method))
        {
            var actor = ResolveActor(context.HttpContext.User);
            if (actor is not null)
            {
                for (var i = 0; i < context.Arguments.Count; i++)
                    Stamp(context.Arguments[i], actor);
            }
        }

        return next(context);
    }

    /// <summary>The name written into records: the sign-in name, else e-mail, display name, subject.</summary>
    internal static string? ResolveActor(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        foreach (var value in new[]
                 {
                     user.FindFirstValue("preferred_username"),
                     user.FindFirstValue(HisHopeProtocolConstants.Claims.Email),
                     user.FindFirstValue(HisHopeProtocolConstants.Claims.Name),
                     user.GetSubject(),
                 })
        {
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }

        return null;
    }

    /// <summary>Overwrites the actor fields of a request object. Returns how many fields were set.</summary>
    internal static int Stamp(object? request, string actor)
    {
        if (request is null || request is string || request.GetType().IsPrimitive) return 0;
        var properties = ActorProperties.GetOrAdd(request.GetType(), static type =>
            type.Namespace?.StartsWith("His.Hope", StringComparison.Ordinal) == true
                ? type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.PropertyType == typeof(string) && p.CanWrite && p.GetIndexParameters().Length == 0
                                && ActorPropertyNames.Contains(p.Name))
                    .ToArray()
                : []);
        foreach (var property in properties)
            property.SetValue(request, actor); // init-only setters of records are writable through reflection
        return properties.Length;
    }
}
