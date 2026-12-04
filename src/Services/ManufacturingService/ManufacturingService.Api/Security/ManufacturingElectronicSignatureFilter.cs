using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using His.Hope.AspNetCore.Authentication;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

/// <summary>
/// Plan 2.1, electronic signatures (21 CFR Part 11 §11.50 / §11.200, EU GMP Annex 11 §14). On a route of
/// <see cref="ManufacturingSignatureRequirements"/> the signed-in user must
/// (a) have authenticated interactively within <c>Manufacturing:Signatures:MaxAuthAgeMinutes</c> (default 5),
///     read from the session token's <c>auth_time</c>;
/// (b) give a reason in the <see cref="ReasonHeader"/> header;
/// and the meaning comes from the table. Otherwise the request is refused with 428 problem+json before the
/// handler runs. When the handler succeeds, the signature is stored in the business-signature store with
/// the SHA-256 of the response body (the record's state after the decision) and its id is returned in
/// <see cref="SignatureIdHeader"/>.
/// </summary>
internal sealed class ManufacturingElectronicSignatureFilter(
    IConfiguration configuration,
    IManufacturingComplianceStore store,
    IOptions<JsonOptions> jsonOptions,
    ILogger<ManufacturingElectronicSignatureFilter> logger) : IEndpointFilter
{
    /// <summary>The reason for the signature, UTF-8 percent-encoded (encodeURIComponent) so any language fits in a header.</summary>
    internal const string ReasonHeader = "X-Signature-Reason";
    /// <summary>Response header carrying the id of the stored signature.</summary>
    internal const string SignatureIdHeader = "X-Signature-Id";
    internal const string ReauthenticationRequired = "signature_reauthentication_required";
    internal const string ReasonRequired = "signature_reason_required";
    internal const string ReasonTooLong = "signature_reason_too_long";
    internal const int DefaultMaxAuthAgeMinutes = 5;
    internal const int MaxReasonLength = 2000;
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(60);

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var requirement = http.GetEndpoint()?.Metadata.GetMetadata<ManufacturingSignatureRequirement>();
        if (requirement is null || !configuration.GetValue("Manufacturing:Signatures:Enabled", true))
            return await next(context);

        var body = context.Arguments.FirstOrDefault(argument =>
            argument is not null && argument.GetType().Namespace?.StartsWith("His.Hope", StringComparison.Ordinal) == true);
        var meaning = requirement.MeaningOf(body);
        if (meaning is null)
            return await next(context); // e.g. a purchase order moved to Submitted: not a signed decision

        var maxAge = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("Manufacturing:Signatures:MaxAuthAgeMinutes", DefaultMaxAuthAgeMinutes), 1, 60));
        var now = DateTimeOffset.UtcNow;
        var user = http.User;
        var subject = user.GetSubject();
        var authenticatedAt = AuthTime(user);
        if (string.IsNullOrWhiteSpace(subject) || authenticatedAt is null ||
            now - authenticatedAt.Value > maxAge || authenticatedAt.Value - now > ClockSkew)
        {
            return Refuse(StatusCodes.Status428PreconditionRequired, ReauthenticationRequired, requirement, meaning, maxAge, authenticatedAt,
                authenticatedAt is null
                    ? "Signing needs a session with an interactive sign-in time (auth_time). Sign in again."
                    : $"Signing needs a sign-in within the last {maxAge.TotalMinutes:0} minutes. Sign in again, then retry.");
        }

        var reason = Reason(http.Request);
        if (string.IsNullOrWhiteSpace(reason))
            return Refuse(StatusCodes.Status428PreconditionRequired, ReasonRequired, requirement, meaning, maxAge, authenticatedAt,
                $"Signing needs a reason in the {ReasonHeader} header.");
        if (reason.Length > MaxReasonLength)
            return Refuse(StatusCodes.Status400BadRequest, ReasonTooLong, requirement, meaning, maxAge, authenticatedAt,
                $"The signature reason is limited to {MaxReasonLength} characters.");

        var result = await next(context);
        if (!Succeeded(result)) return result;

        if (!Guid.TryParse(http.Request.RouteValues[requirement.EntityRouteParameter]?.ToString(), out var entityId))
            throw new InvalidOperationException($"Signed route {requirement.Action} has no entity id in '{requirement.EntityRouteParameter}'.");
        var tenantKey = ManufacturingEndpointHelpers.TenantClaim(http);
        if (string.IsNullOrWhiteSpace(tenantKey))
            throw new InvalidOperationException($"Signed route {requirement.Action} succeeded without a tenant.");

        var signature = await store.RecordElectronicSignatureAsync(new ElectronicSignatureRecord(
            tenantKey, requirement.EntityType, entityId, requirement.Action, meaning, reason,
            subject!, ManufacturingActorIdentityFilter.ResolveActor(user) ?? subject!, now, authenticatedAt!.Value,
            AuthenticationMethods(user), RecordHash(result, http, entityId, body)), http.RequestAborted);
        logger.LogInformation("Electronic signature {SignatureId}: {Action} {EntityType} {EntityId} signed as {Meaning} by {Subject}.",
            signature.Id, requirement.Action, requirement.EntityType, entityId, meaning, subject);
        http.Response.Headers[SignatureIdHeader] = signature.Id.ToString("D");
        return result;
    }

    /// <summary>The session's interactive sign-in time. Tokens without auth_time cannot sign (no fallback to iat:
    /// a BFF session token is re-issued on refresh, so its iat says nothing about when the person proved who they are).</summary>
    internal static DateTimeOffset? AuthTime(ClaimsPrincipal user)
    {
        if (!long.TryParse(user.FindFirst("auth_time")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            return null;
        try { return DateTimeOffset.FromUnixTimeSeconds(seconds); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>amr values; a single JSON-array claim (strict relying-party form) is expanded too.</summary>
    internal static IReadOnlyList<string> AuthenticationMethods(ClaimsPrincipal user)
    {
        var values = new List<string>();
        foreach (var claim in user.FindAll(HisHopeProtocolConstants.Claims.AuthenticationMethod))
        {
            var value = claim.Value.Trim();
            if (value.StartsWith('['))
            {
                try { values.AddRange(JsonSerializer.Deserialize<string[]>(value) ?? []); }
                catch (JsonException) { values.Add(value); }
            }
            else if (value.Length > 0) values.Add(value);
        }

        return values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? Reason(HttpRequest request)
    {
        var raw = request.Headers[ReasonHeader].ToString();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return Uri.UnescapeDataString(raw).Trim(); }
        catch (UriFormatException) { return raw.Trim(); }
    }

    private static bool Succeeded(object? result) => result switch
    {
        IStatusCodeHttpResult { StatusCode: { } code } => code is >= 200 and < 300,
        IResult => false, // a result without a status code (e.g. Forbid/Challenge) is not a completed decision
        _ => true // a plain value is written as 200
    };

    /// <summary>
    /// SHA-256 (hex) of the record's state after the decision: the response value serialized exactly as the
    /// API writes it. A result without a value falls back to the request (method, path, entity id, body).
    /// </summary>
    private string RecordHash(object? result, HttpContext http, Guid entityId, object? body)
    {
        var value = result switch
        {
            IValueHttpResult valueResult => valueResult.Value,
            IResult => null,
            _ => result
        };
        var serializer = jsonOptions.Value.SerializerOptions;
        var material = value is not null
            ? JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), serializer)
            : JsonSerializer.SerializeToUtf8Bytes(new
            {
                method = http.Request.Method,
                path = http.Request.Path.Value,
                entityId,
                body
            }, serializer);
        return Convert.ToHexString(SHA256.HashData(material)).ToLowerInvariant();
    }

    private static IResult Refuse(int status, string errorCode, ManufacturingSignatureRequirement requirement, string meaning,
        TimeSpan maxAge, DateTimeOffset? authenticatedAt, string detail)
    {
        if (status == StatusCodes.Status428PreconditionRequired)
            ManufacturingMetrics.RecordSignatureRequired(errorCode);
        return Results.Problem(
            statusCode: status,
            title: status == StatusCodes.Status428PreconditionRequired ? "Electronic signature required" : "Invalid electronic signature",
            detail: detail,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = errorCode,
                ["signatureMeaning"] = meaning,
                ["signatureAction"] = requirement.Action,
                ["entityType"] = requirement.EntityType,
                ["maxAuthAgeMinutes"] = (int)maxAge.TotalMinutes,
                ["authenticatedAt"] = authenticatedAt,
                ["reasonHeader"] = ReasonHeader,
            });
    }
}
