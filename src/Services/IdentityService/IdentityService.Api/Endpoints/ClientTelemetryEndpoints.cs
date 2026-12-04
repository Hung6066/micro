using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Http.Features;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Minimal client telemetry ingestion for the browser apps: runtime errors and Core Web Vitals.
/// The endpoint is anonymous (errors before sign-in matter) but rate limited, size limited and
/// write-free: every accepted entry becomes one structured log record. The raw body is never
/// logged, and every free-text field is scrubbed again on the server (defense in depth; the
/// clients already scrub before sending).
/// </summary>
public static partial class ClientTelemetryEndpoints
{
    public const string Route = "/api/v1/errors/client-telemetry";
    public const string RateLimitPolicy = "client-telemetry";
    public const string LoggerCategory = "His.Hope.IdentityService.ClientTelemetry";
    public const int MaxBodyBytes = 32 * 1024;
    public const int MaxErrors = 20;
    public const int MaxVitals = 30;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8,
    };

    public static IEndpointRouteBuilder MapClientTelemetryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, HandleAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .WithName("IngestClientTelemetry")
            .WithTags("ClientTelemetry");
        return app;
    }

    /// <summary>
    /// Rate-limit partition: the authenticated subject when the request carries one, otherwise
    /// the caller-supplied fallback (the service's client address / trusted forwarded key).
    /// </summary>
    public static string RateLimitPartitionKey(HttpContext context, string fallbackKey)
    {
        var subject = SubjectId(context.User);
        return subject is not null
            ? $"{RateLimitPolicy}:sub:{subject}"
            : $"{RateLimitPolicy}:{fallbackKey}";
    }

    public static async Task<IResult> HandleAsync(HttpContext context, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength is > MaxBodyBytes)
            return TooLarge(context);

        var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
            sizeFeature.MaxRequestBodySize = MaxBodyBytes;

        byte[]? body;
        try
        {
            body = await ReadBoundedAsync(context.Request.Body, MaxBodyBytes, cancellationToken);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge(context);
        }

        if (body is null)
            return TooLarge(context);

        ClientTelemetryBatch? batch;
        try
        {
            batch = JsonSerializer.Deserialize<ClientTelemetryBatch>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return Invalid("body", "The request body must be a JSON telemetry batch.");
        }

        if (batch is null)
            return Invalid("body", "The request body must be a JSON telemetry batch.");
        if (!ClientTelemetryScrubber.IsValidApp(batch.App))
            return Invalid("app", "app must match ^[a-z0-9][a-z0-9-]{0,63}$.");

        var result = ClientTelemetryProcessor.Process(batch);
        var app = batch.App!;
        var subject = SubjectId(context.User);
        var logger = loggerFactory.CreateLogger(LoggerCategory);

        foreach (var error in result.Errors)
        {
            LogClientError(logger, app, error.Severity, error.Route, error.StatusCode, error.ErrorCode,
                error.CorrelationId, subject, error.Message);
        }

        foreach (var vital in result.Vitals)
            LogClientVital(logger, app, vital.Name, vital.Value, vital.Route, subject);

        return Results.Json(
            new ClientTelemetryResponse(result.Errors.Count + result.Vitals.Count, result.Dropped),
            statusCode: StatusCodes.Status202Accepted);
    }

    private static string? SubjectId(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
            return null;
        var subject = user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        return ClientTelemetryScrubber.ScrubIdentifier(subject, 64);
    }

    private static async Task<byte[]?> ReadBoundedAsync(Stream body, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static IResult TooLarge(HttpContext context) =>
        Results.Problem(
            statusCode: StatusCodes.Status413PayloadTooLarge,
            title: "The telemetry batch is too large.",
            detail: $"The request body must not exceed {MaxBodyBytes} bytes.",
            instance: context.Request.Path);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    [LoggerMessage(EventId = 7301, Level = LogLevel.Warning,
        Message = "Client error reported. App={App} Severity={Severity} Route={Route} StatusCode={StatusCode} ErrorCode={ErrorCode} CorrelationId={CorrelationId} SubjectId={SubjectId} ClientMessage={ClientMessage}")]
    private static partial void LogClientError(ILogger logger, string app, string severity, string route, int? statusCode,
        string? errorCode, string? correlationId, string? subjectId, string clientMessage);

    [LoggerMessage(EventId = 7302, Level = LogLevel.Information,
        Message = "Client web vital reported. App={App} VitalName={VitalName} VitalValue={VitalValue} Route={Route} SubjectId={SubjectId}")]
    private static partial void LogClientVital(ILogger logger, string app, string vitalName, double vitalValue, string route,
        string? subjectId);
}

/// <summary>Request body of <c>POST /api/v1/errors/client-telemetry</c>.</summary>
public sealed class ClientTelemetryBatch
{
    public string? App { get; set; }
    public List<ClientTelemetryErrorInput?>? Errors { get; set; }
    public List<ClientTelemetryVitalInput?>? Vitals { get; set; }
}

public sealed class ClientTelemetryErrorInput
{
    public string? Severity { get; set; }
    public string? Message { get; set; }
    public string? Route { get; set; }
    public int? StatusCode { get; set; }
    public string? ErrorCode { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class ClientTelemetryVitalInput
{
    public string? Name { get; set; }
    public double? Value { get; set; }
    public string? Route { get; set; }
}

public sealed record ClientTelemetryResponse(int Accepted, int Dropped);

public sealed record ClientErrorRecord(
    string Severity, string Message, string Route, int? StatusCode, string? ErrorCode, string? CorrelationId);

public sealed record ClientVitalRecord(string Name, double Value, string Route);

public sealed record ClientTelemetryProcessingResult(
    IReadOnlyList<ClientErrorRecord> Errors, IReadOnlyList<ClientVitalRecord> Vitals, int Dropped);

/// <summary>Applies the batch caps and per-entry validation; unknown or invalid entries are dropped, not rejected.</summary>
public static class ClientTelemetryProcessor
{
    public const int MaxMessageLength = 500;
    public const int MaxRouteLength = 200;
    public const int MaxCodeLength = 64;
    public const double MaxVitalValue = 600_000;

    private static readonly HashSet<string> Severities = new(StringComparer.OrdinalIgnoreCase) { "fatal", "error", "warning" };
    private static readonly HashSet<string> VitalNames = new(StringComparer.OrdinalIgnoreCase) { "LCP", "INP", "CLS", "FCP", "TTFB" };

    public static ClientTelemetryProcessingResult Process(ClientTelemetryBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var dropped = 0;

        var errors = new List<ClientErrorRecord>();
        var errorInputs = batch.Errors ?? [];
        dropped += Math.Max(0, errorInputs.Count - ClientTelemetryEndpoints.MaxErrors);
        foreach (var input in errorInputs.Take(ClientTelemetryEndpoints.MaxErrors))
        {
            var message = ClientTelemetryScrubber.ScrubMessage(input?.Message, MaxMessageLength);
            if (input?.Severity is null || !Severities.Contains(input.Severity) || message.Length == 0)
            {
                dropped++;
                continue;
            }

            errors.Add(new ClientErrorRecord(
                input.Severity.ToLowerInvariant(),
                message,
                ClientTelemetryScrubber.ScrubRoute(input.Route, MaxRouteLength),
                input.StatusCode is >= 0 and <= 599 ? input.StatusCode : null,
                ClientTelemetryScrubber.ScrubIdentifier(input.ErrorCode, MaxCodeLength),
                ClientTelemetryScrubber.ScrubIdentifier(input.CorrelationId, MaxCodeLength)));
        }

        var vitals = new List<ClientVitalRecord>();
        var vitalInputs = batch.Vitals ?? [];
        dropped += Math.Max(0, vitalInputs.Count - ClientTelemetryEndpoints.MaxVitals);
        foreach (var input in vitalInputs.Take(ClientTelemetryEndpoints.MaxVitals))
        {
            if (input?.Name is null || !VitalNames.Contains(input.Name) ||
                input.Value is not { } value || !double.IsFinite(value) || value < 0 || value > MaxVitalValue)
            {
                dropped++;
                continue;
            }

            vitals.Add(new ClientVitalRecord(
                input.Name.ToUpperInvariant(),
                value,
                ClientTelemetryScrubber.ScrubRoute(input.Route, MaxRouteLength)));
        }

        return new ClientTelemetryProcessingResult(errors, vitals, dropped);
    }
}

/// <summary>Server-side scrubbing of client-supplied telemetry text.</summary>
public static partial class ClientTelemetryScrubber
{
    public const string EmailMask = "[email]";
    public const string TokenMask = "[token]";
    public const string SecretMask = "[redacted]";

    public static bool IsValidApp(string? app) => app is not null && AppPattern().IsMatch(app);

    /// <summary>Keeps only the path: drops scheme/host/user info, query string and fragment.</summary>
    public static string ScrubRoute(string? route, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(route))
            return string.Empty;

        var value = route.Trim();
        var cut = value.IndexOfAny(['?', '#']);
        if (cut >= 0)
            value = value[..cut];

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            value = uri.AbsolutePath;

        return Truncate(MaskSensitive(ReplaceControlCharacters(value)), maxLength);
    }

    /// <summary>Masks e-mail addresses, bearer/JWT tokens and long hex/base64 runs, then truncates.</summary>
    public static string ScrubMessage(string? message, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        // Bound the regex work; anything past this point is cut by the final truncation anyway.
        if (message.Length > maxLength * 4)
            message = message[..(maxLength * 4)];

        return Truncate(MaskSensitive(ReplaceControlCharacters(message)).Trim(), maxLength);
    }

    /// <summary>Short identifiers (error codes, correlation ids): a restricted character set and length.</summary>
    public static string? ScrubIdentifier(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var filtered = new string(value.Trim()
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':')
            .ToArray());
        return filtered.Length == 0 ? null : Truncate(filtered, maxLength);
    }

    public static string MaskSensitive(string value)
    {
        value = BearerPattern().Replace(value, "Bearer " + SecretMask);
        value = JwtPattern().Replace(value, TokenMask);
        value = EmailPattern().Replace(value, EmailMask);
        value = LongRunPattern().Replace(value, match =>
            match.Value.Any(char.IsAsciiDigit) || match.Value.All(char.IsAsciiHexDigit) ? SecretMask : match.Value);
        return value;
    }

    private static string ReplaceControlCharacters(string value) =>
        string.Create(value.Length, value, (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsControl(source[i]) ? ' ' : source[i];
        });

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;
        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AppPattern();

    [GeneratedRegex(@"\bbearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex BearerPattern();

    // A JWT header always starts with "eyJ" ({"); other three-segment base64url values only
    // count as tokens when every segment is long, so host names stay readable.
    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*|[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex EmailPattern();

    // Long hex/base64 runs; identifiers made of letters only (e.g. Angular error names) are kept.
    [GeneratedRegex(@"[A-Za-z0-9+/_=-]{32,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex LongRunPattern();
}
