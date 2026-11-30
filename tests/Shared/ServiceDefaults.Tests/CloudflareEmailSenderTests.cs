using System.Net;
using System.Text;
using System.Text.Json;
using His.Hope.Secrets;
using His.Hope.ServiceDefaults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace His.Hope.ServiceDefaults.Tests;

public sealed class CloudflareEmailSenderTests
{
    private const string AccountId = "0123456789abcdef0123456789abcdef";
    private const string Token = "cf-test-token-value";

    [Fact]
    public async Task Sends_text_mail_to_the_account_endpoint_with_the_vault_token()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, """
            {"success":true,"errors":[],"result":{"message_id":"m-1","delivered":["user@example.test"],"permanent_bounces":[],"queued":[],"suppressed_recipients":[]}}
            """);
        using var provider = Build(handler, endpoint: null);

        await provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "Subject", "Body text");

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"https://api.cloudflare.com/client/v4/accounts/{AccountId}/email/sending/send", request.Uri);
        Assert.Equal($"Bearer {Token}", request.Authorization);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal("no-reply@example.test", json.RootElement.GetProperty("from").GetString());
        Assert.Equal("user@example.test", json.RootElement.GetProperty("to")[0].GetString());
        Assert.Equal("Subject", json.RootElement.GetProperty("subject").GetString());
        Assert.Equal("Body text", json.RootElement.GetProperty("text").GetString());
        Assert.False(json.RootElement.TryGetProperty("html", out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 10001)]
    [InlineData(HttpStatusCode.BadRequest, 10200)]
    [InlineData(HttpStatusCode.BadRequest, 10202)]
    [InlineData(HttpStatusCode.Forbidden, 10102)]
    [InlineData(HttpStatusCode.Forbidden, 10208)]
    public async Task Permanent_error_codes_are_not_retryable(HttpStatusCode status, int code)
    {
        var logs = new ListLoggerProvider();
        using var provider = Build(new ScriptedHandler(status, ErrorBody(code)), logs: logs);

        var exception = await Assert.ThrowsAsync<ExternalEmailPermanentFailureException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("john.doe@example.test", "s", "b"));

        Assert.Equal(code.ToString(System.Globalization.CultureInfo.InvariantCulture), exception.Code);
        Assert.Contains(logs.Messages, message => message.Contains("j***@example.test", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains("john.doe", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(Token, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 10004)]
    [InlineData(HttpStatusCode.InternalServerError, 10000)]
    [InlineData(HttpStatusCode.BadGateway, 0)]
    [InlineData(HttpStatusCode.BadRequest, 10999)]
    public async Task Rate_limits_and_server_errors_are_retryable(HttpStatusCode status, int code)
    {
        using var provider = Build(new ScriptedHandler(status, ErrorBody(code)));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
    }

    [Fact]
    public async Task Success_false_with_a_2xx_status_is_a_failure()
    {
        using var provider = Build(new ScriptedHandler(HttpStatusCode.OK, ErrorBody(10000)));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
    }

    [Theory]
    [InlineData("permanent_bounces", "recipient_bounced")]
    [InlineData("suppressed_recipients", "recipient_suppressed")]
    public async Task Bounced_or_suppressed_recipient_is_permanent(string list, string expectedCode)
    {
        var body = $$$"""
            {"success":true,"errors":[],"result":{"message_id":"m-2","delivered":[],"queued":[],"{{{list}}}":["User@Example.test"]}}
            """;
        using var provider = Build(new ScriptedHandler(HttpStatusCode.OK, body));

        var exception = await Assert.ThrowsAsync<ExternalEmailPermanentFailureException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
        Assert.Equal(expectedCode, exception.Code);
    }

    [Fact]
    public async Task Missing_token_in_vault_means_not_configured_and_sends_nothing()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, "{}");
        using var provider = Build(handler, token: null);

        await Assert.ThrowsAsync<ExternalProviderNotConfiguredException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Rejected_token_means_not_configured()
    {
        using var provider = Build(new ScriptedHandler(HttpStatusCode.Unauthorized, ErrorBody(10000)));

        await Assert.ThrowsAsync<ExternalProviderNotConfiguredException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
    }

    [Fact]
    public async Task Endpoint_override_is_used_for_tests()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK, """{"success":true,"errors":[],"result":{"delivered":["a@b.test"]}}""");
        using var provider = Build(handler, endpoint: "https://cf.example.test/send");

        await provider.GetRequiredService<IExternalEmailSender>().SendAsync("a@b.test", "s", "b");

        Assert.Equal("https://cf.example.test/send", Assert.Single(handler.Requests).Uri);
    }

    [Theory]
    [InlineData("john.doe@example.com", "j***@example.com")]
    [InlineData("a@b.vn", "a***@b.vn")]
    [InlineData("not-an-address", "***")]
    [InlineData(null, "(none)")]
    public void Masks_the_local_part(string? address, string expected) =>
        Assert.Equal(expected, ExternalEmailAddress.Mask(address));

    [Fact]
    public void Noop_and_disabled_do_not_deliver()
    {
        Assert.False(new EmailProviderOptions().DeliversMail);
        Assert.False(new EmailProviderOptions { Enabled = true, Provider = "noop" }.DeliversMail);
        Assert.False(new EmailProviderOptions { Enabled = false, Provider = "cloudflare" }.DeliversMail);
        Assert.True(new EmailProviderOptions { Enabled = true, Provider = "cloudflare" }.DeliversMail);
    }

    private static string ErrorBody(int code) =>
        $$$"""{"success":false,"errors":[{"code":{{{code}}},"message":"error"}],"result":null}""";

    private static ServiceProvider Build(
        ScriptedHandler handler, string? endpoint = null, string? token = Token, ListLoggerProvider? logs = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ExternalProviders:Email:Enabled"] = "true",
            ["ExternalProviders:Email:Provider"] = "cloudflare",
            ["ExternalProviders:Email:AccountId"] = AccountId,
            ["ExternalProviders:Email:From"] = "no-reply@example.test",
            ["ExternalProviders:Email:ApiKeySecretPath"] = "email/cloudflare",
            ["ExternalProviders:Email:ApiKeySecretKey"] = "api_key",
            ["ExternalProviders:Email:Endpoint"] = endpoint
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            if (logs is not null)
                builder.AddProvider(logs);
        });
        services.AddHisHopeExternalProviderBindings(configuration);
        services.AddSingleton<IVaultSecretProvider>(new SingleSecret(token));
        services.AddSingleton<IHttpClientFactory>(new FixedFactory(handler));
        return services.BuildServiceProvider();
    }

    private sealed class SingleSecret(string? token) : IVaultSecretProvider
    {
        public Task<string?> GetAsync(string path, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(path == "email/cloudflare" && key == "api_key" ? token : null);

        public Task PutAsync(string path, string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FixedFactory(ScriptedHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class ScriptedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<(string Uri, string? Authorization, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((
                request.RequestUri?.ToString() ?? string.Empty,
                request.Headers.Authorization?.ToString(),
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            };
        }
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => new ListLogger(Messages);
        public void Dispose() { }

        private sealed class ListLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (messages)
                    messages.Add(formatter(state, exception));
            }
        }
    }
}
