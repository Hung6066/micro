using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using His.Hope.IdentityService.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Handler-level tests for POST /api/v1/errors/client-telemetry: run without the container
/// fixture, against the same handler the endpoint maps.
/// </summary>
public sealed class ClientTelemetryHandlerTests
{
    private const string Jwt =
        "eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4ifQ.c2lnbmF0dXJlLXNpZ25hdHVyZS1zaWduYXR1cmU";

    [Fact]
    public async Task Valid_batch_is_accepted_and_logged_as_structured_entries()
    {
        var (result, logs) = await InvokeAsync(new
        {
            app = "internal-operator-app",
            errors = new object[]
            {
                new { severity = "error", message = "Http failure", route = "/orders", statusCode = 500, errorCode = "ORDERS.LOAD_FAILED", correlationId = "abc-123" },
                new { severity = "fatal", message = "Chunk load failed", route = "/dashboard" },
            },
            vitals = new object[]
            {
                new { name = "LCP", value = 1234.5, route = "/dashboard" },
                new { name = "CLS", value = 0.02, route = "/dashboard" },
            },
        });

        AssertAccepted(result, accepted: 4, dropped: 0);
        Assert.Equal(2, logs.Count(entry => entry.Level == LogLevel.Warning));
        Assert.Equal(2, logs.Count(entry => entry.Level == LogLevel.Information));
        var first = logs.First(entry => entry.Level == LogLevel.Warning);
        Assert.Equal("internal-operator-app", first.Properties["App"]);
        Assert.Equal("error", first.Properties["Severity"]);
        Assert.Equal(500, first.Properties["StatusCode"]);
        Assert.Equal("ORDERS.LOAD_FAILED", first.Properties["ErrorCode"]);
        Assert.Equal("abc-123", first.Properties["CorrelationId"]);
        Assert.Null(first.Properties["SubjectId"]);
        var vital = logs.First(entry => entry.Level == LogLevel.Information);
        Assert.Equal("LCP", vital.Properties["VitalName"]);
        Assert.Equal(1234.5, vital.Properties["VitalValue"]);
    }

    [Fact]
    public async Task Error_and_vital_caps_drop_the_extra_entries()
    {
        var errors = Enumerable.Range(0, 21).Select(i => new { severity = "warning", message = $"m{i}", route = "/x" }).ToArray();
        var vitals = Enumerable.Range(0, 31).Select(_ => new { name = "INP", value = 80.0, route = "/x" }).ToArray();

        var (result, _) = await InvokeAsync(new { app = "internal-operator-app", errors });
        AssertAccepted(result, accepted: 20, dropped: 1);

        (result, _) = await InvokeAsync(new { app = "internal-operator-app", vitals });
        AssertAccepted(result, accepted: 30, dropped: 1);
    }

    [Fact]
    public async Task Unknown_vital_names_severities_and_out_of_range_values_are_dropped_not_rejected()
    {
        var (result, _) = await InvokeAsync(new
        {
            app = "internal-operator-app",
            errors = new object[]
            {
                new { severity = "debug", message = "nope", route = "/" },
                new { severity = "error", message = "ok", route = "/" },
            },
            vitals = new object[]
            {
                new { name = "FID", value = 10.0, route = "/" },
                new { name = "TTFB", value = 700_000.0, route = "/" },
                new { name = "FCP", value = -1.0, route = "/" },
                new { name = "TTFB", value = 120.0, route = "/" },
            },
        });

        AssertAccepted(result, accepted: 2, dropped: 4);
    }

    [Theory]
    [InlineData("""{"app":"Internal_App"}""")]
    [InlineData("""{"app":"-starts-with-dash"}""")]
    [InlineData("""{"app":"internal-operator-app\n"}""")]
    [InlineData("""{"errors":[]}""")]
    [InlineData("""{"app":"internal-operator-app","errors":"not-a-list"}""")]
    [InlineData("""not json""")]
    [InlineData("")]
    public async Task Invalid_app_or_malformed_body_is_a_validation_problem(string body)
    {
        var (result, logs) = await InvokeRawAsync(body);

        Assert.Equal(StatusCodes.Status400BadRequest, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(logs);
    }

    [Fact]
    public async Task Body_over_32_KiB_is_rejected_with_413()
    {
        var huge = JsonSerializer.Serialize(new
        {
            app = "internal-operator-app",
            errors = new[] { new { severity = "error", message = new string('a', ClientTelemetryEndpoints.MaxBodyBytes), route = "/" } },
        });

        // Declared length over the limit and a chunked body (no Content-Length) both stop at 413.
        var (declared, _) = await InvokeRawAsync(huge, declareLength: true);
        var (chunked, logs) = await InvokeRawAsync(huge, declareLength: false);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, ((IStatusCodeHttpResult)declared).StatusCode);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, ((IStatusCodeHttpResult)chunked).StatusCode);
        Assert.Empty(logs);
    }

    [Fact]
    public async Task Logged_entries_are_scrubbed_and_carry_the_subject_but_never_the_raw_body()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "6f1c2c8e-0000-4000-8000-000000000001"),
            new Claim(ClaimTypes.Email, "operator@nacoms.example"),
        ], authenticationType: "Test"));

        var (result, logs) = await InvokeAsync(new
        {
            app = "internal-operator-app",
            errors = new[]
            {
                new
                {
                    severity = "error",
                    message = $"Failed for jane.doe@abc-group.example with Bearer {Jwt} and {Jwt}",
                    route = "https://ops.example/orders/42?token=secret#frag",
                },
            },
        }, user);

        AssertAccepted(result, accepted: 1, dropped: 0);
        var entry = Assert.Single(logs);
        Assert.Equal("/orders/42", entry.Properties["Route"]);
        Assert.Equal("6f1c2c8e-0000-4000-8000-000000000001", entry.Properties["SubjectId"]);
        var message = (string)entry.Properties["ClientMessage"]!;
        Assert.DoesNotContain("jane.doe", message);
        Assert.DoesNotContain("eyJ", message);
        Assert.Contains(ClientTelemetryScrubber.EmailMask, message);
        Assert.Contains(ClientTelemetryScrubber.TokenMask, message);
        Assert.DoesNotContain("operator@nacoms.example", entry.Formatted);
        Assert.DoesNotContain("token=secret", entry.Formatted);
    }

    private static void AssertAccepted(IResult result, int accepted, int dropped)
    {
        Assert.Equal(StatusCodes.Status202Accepted, ((IStatusCodeHttpResult)result).StatusCode);
        var value = Assert.IsType<ClientTelemetryResponse>(((IValueHttpResult)result).Value);
        Assert.Equal(new ClientTelemetryResponse(accepted, dropped), value);
    }

    private static Task<(IResult Result, List<CapturedLog> Logs)> InvokeAsync(object body, ClaimsPrincipal? user = null) =>
        InvokeRawAsync(JsonSerializer.Serialize(body), user: user);

    private static async Task<(IResult Result, List<CapturedLog> Logs)> InvokeRawAsync(
        string body, bool declareLength = true, ClaimsPrincipal? user = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = ClientTelemetryEndpoints.Route;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(bytes);
        if (declareLength)
            context.Request.ContentLength = bytes.Length;
        if (user is not null)
            context.User = user;

        var provider = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        var result = await ClientTelemetryEndpoints.HandleAsync(context, loggerFactory, CancellationToken.None);
        return (result, provider.Logs);
    }

    internal sealed record CapturedLog(LogLevel Level, string Formatted, IReadOnlyDictionary<string, object?> Properties);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<CapturedLog> Logs { get; } = [];
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Logs);
        public void Dispose() { }
    }

    private sealed class CapturingLogger(string category, List<CapturedLog> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (category != ClientTelemetryEndpoints.LoggerCategory)
                return;
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(pair => pair.Key, pair => pair.Value)
                : new Dictionary<string, object?>();
            logs.Add(new CapturedLog(logLevel, formatter(state, exception), properties));
        }
    }
}

public sealed class ClientTelemetryScrubberTests
{
    [Theory]
    [InlineData("/orders/42?token=abc", "/orders/42")]
    [InlineData("/orders#section", "/orders")]
    [InlineData("https://user:pw@ops.example/orders/7?x=1", "/orders/7")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void Route_keeps_only_the_path(string? input, string expected) =>
        Assert.Equal(expected, ClientTelemetryScrubber.ScrubRoute(input, 200));

    [Fact]
    public void Route_is_truncated_to_the_limit() =>
        Assert.Equal(200, ClientTelemetryScrubber.ScrubRoute("/" + new string('x', 500), 200).Length);

    [Theory]
    [InlineData("user jane.doe@abc-group.example failed", "user [email] failed")]
    [InlineData("Authorization: Bearer abc.def-ghi_123", "Authorization: Bearer [redacted]")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig-part_1 leaked", "token [token] leaked")]
    [InlineData("key 0123456789abcdef0123456789abcdef end", "key [redacted] end")]
    [InlineData("b64 QWxhZGRpbjpvcGVuIHNlc2FtZQ1234567890abcdef== end", "b64 [redacted] end")]
    [InlineData("ExpressionChangedAfterItHasBeenCheckedError at component", "ExpressionChangedAfterItHasBeenCheckedError at component")]
    [InlineData("GET https://identity.nacoms.example/api failed", "GET https://identity.nacoms.example/api failed")]
    [InlineData("line1\r\nline2", "line1  line2")]
    public void Message_masks_secrets_and_personal_data(string input, string expected) =>
        Assert.Equal(expected, ClientTelemetryScrubber.ScrubMessage(input, 500));

    [Fact]
    public void Message_is_truncated_to_the_limit() =>
        Assert.Equal(500, ClientTelemetryScrubber.ScrubMessage(new string('x', 5000), 500).Length);

    [Theory]
    [InlineData("internal-operator-app", true)]
    [InlineData("a", true)]
    [InlineData("Internal", false)]
    [InlineData("-x", false)]
    [InlineData("app_name", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void App_must_be_a_lowercase_slug(string? app, bool valid) =>
        Assert.Equal(valid, ClientTelemetryScrubber.IsValidApp(app));

    [Fact]
    public void App_longer_than_64_characters_is_invalid() =>
        Assert.False(ClientTelemetryScrubber.IsValidApp(new string('a', 65)));

    [Fact]
    public void Rate_limit_partition_uses_the_subject_when_authenticated_else_the_client_key()
    {
        var anonymous = new DefaultHttpContext();
        Assert.Equal("client-telemetry:10.0.0.1", ClientTelemetryEndpoints.RateLimitPartitionKey(anonymous, "10.0.0.1"));

        var signedIn = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test")),
        };
        Assert.Equal("client-telemetry:sub:user-1", ClientTelemetryEndpoints.RateLimitPartitionKey(signedIn, "10.0.0.1"));
    }
}

/// <summary>End-to-end through the real IdentityService pipeline (routing, rate limiter, auth).</summary>
[Collection("IdentityServiceIntegration")]
public sealed class ClientTelemetryEndpointTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Anonymous_batch_reaches_the_endpoint_and_returns_counts()
    {
        var response = await PostAsync(JsonContent.Create(new
        {
            app = "internal-operator-app",
            errors = new[] { new { severity = "error", message = "boom", route = "/x" } },
            vitals = new[] { new { name = "LCP", value = 900.0, route = "/x" }, new { name = "FID", value = 1.0, route = "/x" } },
        }), $"telemetry-{Guid.NewGuid():N}");

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{(int)response.StatusCode} {body}");
        using var json = JsonDocument.Parse(body);
        Assert.Equal(2, json.RootElement.GetProperty("accepted").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("dropped").GetInt32());
    }

    [Fact]
    public async Task Invalid_app_and_oversized_body_are_rejected()
    {
        var invalid = await PostAsync(JsonContent.Create(new { app = "Bad App" }), $"telemetry-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);

        var oversized = await PostAsync(
            new StringContent($$"""{"app":"internal-operator-app","errors":[{"severity":"error","message":"{{new string('a', 40_000)}}"}]}""",
                Encoding.UTF8, "application/json"),
            $"telemetry-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    [Fact]
    public async Task Rate_limit_returns_429_after_the_default_30_requests_per_minute()
    {
        var key = $"telemetry-{Guid.NewGuid():N}";
        for (var i = 0; i < 30; i++)
        {
            var ok = await PostAsync(JsonContent.Create(new { app = "internal-operator-app" }), key);
            Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        }

        var limited = await PostAsync(JsonContent.Create(new { app = "internal-operator-app" }), key);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    private async Task<HttpResponseMessage> PostAsync(HttpContent content, string rateLimitKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ClientTelemetryEndpoints.Route) { Content = content };
        request.Headers.Add("X-RateLimit-Key", rateLimitKey);
        return await fixture.AnonymousClient.SendAsync(request);
    }
}
