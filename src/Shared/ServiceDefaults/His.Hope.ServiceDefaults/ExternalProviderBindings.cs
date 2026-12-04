using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace His.Hope.ServiceDefaults;

public interface IExternalEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default);
}

public interface ISmsSender
{
    Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken = default);
}

public interface IFirebasePushSender
{
    Task SendAsync(string deviceToken, string title, string body, CancellationToken cancellationToken = default);

    /// <summary>As <see cref="SendAsync(string,string,string,CancellationToken)"/> with an FCM data map (string values).</summary>
    Task SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken cancellationToken = default) =>
        SendAsync(deviceToken, title, body, cancellationToken);
}

public interface IPaymentProvider
{
    Task<PaymentProviderResult> AuthorizeAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> CaptureAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> RefundAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default);
}

public interface IShipmentProvider
{
    Task<ShipmentProviderResult> CreateAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default);
    Task<ShipmentProviderResult> DispatchAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default);
    Task CancelAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default);
}

public sealed record PaymentProviderRequest(
    Guid OrderId, string TenantKey, decimal Amount, string Currency, string IdempotencyKey,
    string? ProviderPaymentId = null);

public sealed record PaymentProviderResult(
    bool Succeeded, string ProviderPaymentId, string? FailureCode = null);

public sealed record ShipmentProviderRequest(
    Guid OrderId, string TenantKey, string IdempotencyKey, string? ProviderShipmentId = null);

public sealed record ShipmentProviderResult(
    bool Succeeded, string ProviderShipmentId, string? FailureCode = null);

public static class ExternalProviderBindingExtensions
{
    public static IServiceCollection AddHisHopeExternalProviderBindings(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<EmailProviderOptions>()
            .Bind(configuration.GetSection(EmailProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<SmsProviderOptions>()
            .Bind(configuration.GetSection(SmsProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<FirebaseProviderOptions>()
            .Bind(configuration.GetSection(FirebaseProviderOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.CredentialsJson))
                {
                    options.CredentialsJson = configuration["PushProviders:FirebaseCredentialsJson"] ?? string.Empty;
                    options.CredentialsFile = configuration["PushProviders:FirebaseCredentialsFile"] ?? options.CredentialsFile;
                    options.CredentialsSecretPath = configuration["PushProviders:FirebaseCredentialsSecretPath"] ?? options.CredentialsSecretPath;
                    options.CredentialsSecretKey = configuration["PushProviders:FirebaseCredentialsSecretKey"] ?? options.CredentialsSecretKey;
                    options.Enabled = options.Enabled || !string.IsNullOrWhiteSpace(options.CredentialsJson) || !string.IsNullOrWhiteSpace(options.CredentialsFile) || !string.IsNullOrWhiteSpace(options.CredentialsSecretPath);
                }
                if (string.IsNullOrWhiteSpace(options.CredentialsJson) &&
                    !string.IsNullOrWhiteSpace(options.CredentialsFile) &&
                    File.Exists(options.CredentialsFile))
                    options.CredentialsJson = File.ReadAllText(options.CredentialsFile);
            })
            .ValidateOnStart();
        services.AddOptions<PaymentProviderOptions>()
            .Bind(configuration.GetSection(PaymentProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<ShipmentProviderOptions>()
            .Bind(configuration.GetSection(ShipmentProviderOptions.SectionName))
            .ValidateOnStart();

        services.AddHisHopeExternalHttpClient("external-email", "external.email");
        services.AddHisHopeExternalHttpClient("external-sms", "external.sms");
        services.AddHisHopeExternalHttpClient("firebase-oauth", "external.firebase.oauth", client =>
            client.BaseAddress = new Uri("https://oauth2.googleapis.com/"));
        services.AddHisHopeExternalHttpClient("firebase-messaging", "external.firebase.messaging");
        services.AddHisHopeExternalHttpClient("external-apns", "external.apns");
        services.AddHisHopeExternalHttpClient("external-payment", "external.payment");
        services.AddHisHopeExternalHttpClient("external-shipment", "external.shipment");
        services.AddSingleton<IExternalEmailSender, HttpExternalEmailSender>();
        services.AddSingleton<ISmsSender, HttpSmsSender>();
        services.AddSingleton<IFirebasePushSender, FirebasePushSender>();
        services.AddSingleton<IPaymentProvider, HttpPaymentProvider>();
        services.AddSingleton<IShipmentProvider, HttpShipmentProvider>();
        return services;
    }
}

internal sealed class HttpPaymentProvider(
    IHttpClientFactory clients,
    IVaultSecretProvider secrets,
    IOptions<PaymentProviderOptions> settings,
    ILogger<HttpPaymentProvider> logger) : IPaymentProvider
{
    public Task<PaymentProviderResult> AuthorizeAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("authorize", request, cancellationToken);

    public Task<PaymentProviderResult> CaptureAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("capture", request, cancellationToken);

    public Task<PaymentProviderResult> RefundAsync(PaymentProviderRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("refund", request, cancellationToken);

    private async Task<PaymentProviderResult> SendAsync(string operation, PaymentProviderRequest request, CancellationToken ct)
    {
        var options = settings.Value;
        if (!options.Enabled || options.Provider.Equals("not-configured", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Payment provider is not configured.");
        if (!options.Provider.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var baseUri))
            throw new InvalidOperationException("Payment provider requires a valid HTTP endpoint.");

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, operation))
        {
            Content = JsonContent.Create(request)
        };
        await HttpExternalEmailSender.AddApiKeyAsync(message, options.ApiKeySecretPath, options.ApiKeySecretKey, secrets, ct);
        using var response = await clients.CreateClient("external-payment").SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Payment provider operation {Operation} failed with status {StatusCode}", operation, (int)response.StatusCode);
            throw new HttpRequestException($"Payment provider operation failed with {(int)response.StatusCode}.");
        }
        var result = await response.Content.ReadFromJsonAsync<PaymentProviderResult>(cancellationToken: ct);
        return result ?? throw new InvalidOperationException("Payment provider returned an empty response.");
    }
}

internal sealed class HttpShipmentProvider(
    IHttpClientFactory clients,
    IVaultSecretProvider secrets,
    IOptions<ShipmentProviderOptions> settings,
    ILogger<HttpShipmentProvider> logger) : IShipmentProvider
{
    public Task<ShipmentProviderResult> CreateAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default) =>
        SendAsync("shipments", HttpMethod.Post, request, cancellationToken);

    public Task<ShipmentProviderResult> DispatchAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default) =>
        SendAsync($"shipments/{Uri.EscapeDataString(request.ProviderShipmentId ?? throw new InvalidOperationException("Provider shipment id is required."))}/dispatch", HttpMethod.Post, request, cancellationToken);

    public async Task CancelAsync(ShipmentProviderRequest request, CancellationToken cancellationToken = default)
    {
        await SendAsync($"shipments/{Uri.EscapeDataString(request.ProviderShipmentId ?? throw new InvalidOperationException("Provider shipment id is required."))}", HttpMethod.Delete, request, cancellationToken);
    }

    private async Task<ShipmentProviderResult> SendAsync(string path, HttpMethod method, ShipmentProviderRequest request, CancellationToken ct)
    {
        var options = settings.Value;
        if (!options.Enabled || options.Provider.Equals("not-configured", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Shipment provider is not configured.");
        if (!options.Provider.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var baseUri))
            throw new InvalidOperationException("Shipment provider requires a valid HTTP endpoint.");

        using var message = new HttpRequestMessage(method, new Uri(baseUri, path))
        {
            Content = JsonContent.Create(request)
        };
        await HttpExternalEmailSender.AddApiKeyAsync(message, options.ApiKeySecretPath, options.ApiKeySecretKey, secrets, ct);
        using var response = await clients.CreateClient("external-shipment").SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Shipment provider operation {Path} failed with status {StatusCode}", path, (int)response.StatusCode);
            throw new HttpRequestException($"Shipment provider operation failed with {(int)response.StatusCode}.");
        }
        if (method == HttpMethod.Delete)
            return new ShipmentProviderResult(true, request.ProviderShipmentId!);
        var result = await response.Content.ReadFromJsonAsync<ShipmentProviderResult>(cancellationToken: ct);
        return result ?? throw new InvalidOperationException("Shipment provider returned an empty response.");
    }
}

/// <summary>Recipient addresses in logs: only the first character of the local part and the domain.</summary>
public static class ExternalEmailAddress
{
    /// <summary>j***@example.com; never the full local part.</summary>
    public static string Mask(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "(none)";
        var trimmed = address.Trim();
        var at = trimmed.LastIndexOf('@');
        return at <= 0 ? "***" : $"{trimmed[0]}***{trimmed[at..]}";
    }
}

/// <summary>
/// The provider cannot send yet: no Vault path, no secret in Vault, no account id. A caller
/// with a durable queue keeps the message and tries again later instead of spending a retry.
/// </summary>
public sealed class ExternalProviderNotConfiguredException(string message) : InvalidOperationException(message);

/// <summary>
/// The provider refused this message for a reason a retry cannot fix (invalid sender or
/// recipient, unverified domain, suppressed or bounced recipient). Do not retry it.
/// </summary>
public sealed class ExternalEmailPermanentFailureException(string code, string message) : Exception(message)
{
    /// <summary>Provider error code, or recipient_suppressed / recipient_bounced.</summary>
    public string Code { get; } = code;
}

internal sealed class HttpExternalEmailSender(
    IHttpClientFactory clients,
    IVaultSecretProvider secrets,
    IOptions<EmailProviderOptions> settings,
    ILogger<HttpExternalEmailSender> logger) : IExternalEmailSender
{
    public const string CloudflareApiBase = "https://api.cloudflare.com/client/v4/accounts/";

    // Cloudflare Email Sending errors that a retry cannot fix.
    private static readonly HashSet<int> PermanentBadRequestCodes = [10001, 10200, 10201, 10202];
    private static readonly HashSet<int> PermanentForbiddenCodes = [10102, 10105, 10203, 10207, 10208];

    public async Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        var options = settings.Value;
        if (!options.DeliversMail) return;
        if (options.Provider.Equals(EmailProviderOptions.CloudflareProvider, StringComparison.OrdinalIgnoreCase))
        {
            await SendCloudflareAsync(options, to, subject, body, cancellationToken);
            return;
        }
        if (options.Provider.Equals(EmailProviderOptions.SmtpProvider, StringComparison.OrdinalIgnoreCase))
        {
            await SendSmtpAsync(options, to, subject, body, cancellationToken);
            return;
        }
        if (!options.Provider.Equals(EmailProviderOptions.HttpProvider, StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint))
            throw new InvalidOperationException("External email provider is not configured with a valid HTTP endpoint.");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { to, subject, body, from = options.From })
        };
        await AddApiKeyAsync(request, options.ApiKeySecretPath, options.ApiKeySecretKey, secrets, cancellationToken);
        using var response = await clients.CreateClient("external-email").SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("External email provider failed with status {StatusCode}", (int)response.StatusCode);
            throw new HttpRequestException($"External email provider failed with {(int)response.StatusCode}.");
        }
    }

    /// <summary>
    /// Cloudflare Email Sending: POST {CloudflareApiBase}{AccountId}/email/sending/send with a
    /// bearer API token from Vault and {from, to[], subject, text}. Non-2xx or success=false
    /// throws: <see cref="ExternalEmailPermanentFailureException"/> for codes a retry cannot
    /// fix, <see cref="HttpRequestException"/> otherwise (429, 5xx). A recipient reported as
    /// bounced or suppressed is a permanent failure too.
    /// </summary>
    private async Task SendCloudflareAsync(EmailProviderOptions options, string to, string subject, string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.From))
            throw new ExternalProviderNotConfiguredException("Cloudflare e-mail provider requires ExternalProviders:Email:From.");
        Uri endpoint;
        if (!string.IsNullOrWhiteSpace(options.Endpoint))
        {
            if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out endpoint!))
                throw new ExternalProviderNotConfiguredException("ExternalProviders:Email:Endpoint is not an absolute URL.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(options.AccountId))
                throw new ExternalProviderNotConfiguredException("Cloudflare e-mail provider requires ExternalProviders:Email:AccountId.");
            endpoint = new Uri($"{CloudflareApiBase}{Uri.EscapeDataString(options.AccountId.Trim())}/email/sending/send");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { from = options.From, to = new[] { to }, subject, text = body })
        };
        await AddApiKeyAsync(request, options.ApiKeySecretPath, options.ApiKeySecretKey, secrets, ct);
        using var response = await clients.CreateClient("external-email").SendAsync(request, ct);
        var result = await ReadCloudflareResponseAsync(response, ct);
        var status = (int)response.StatusCode;

        if (!response.IsSuccessStatusCode || result?.Success != true)
        {
            var code = result?.Errors?.FirstOrDefault()?.Code;
            if ((status == 400 && code is { } badRequest && PermanentBadRequestCodes.Contains(badRequest)) ||
                (status == 403 && code is { } forbidden && PermanentForbiddenCodes.Contains(forbidden)))
            {
                logger.LogWarning("Cloudflare e-mail to {Recipient} refused permanently: status {StatusCode}, code {Code}.",
                    MaskAddress(to), status, code);
                throw new ExternalEmailPermanentFailureException(
                    code.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    $"Cloudflare e-mail refused with code {code}.");
            }
            if (status is 401 or 403)
            {
                // A wrong, expired or under-privileged token: the queue keeps the mail
                // until the token in Vault is fixed.
                logger.LogWarning("Cloudflare e-mail token was rejected: status {StatusCode}, code {Code}.", status, code);
                throw new ExternalProviderNotConfiguredException($"Cloudflare rejected the e-mail API token ({status}).");
            }
            logger.LogWarning("Cloudflare e-mail failed: status {StatusCode}, code {Code}; it will be retried.", status, code);
            throw new HttpRequestException($"Cloudflare e-mail failed with {status} (code {code?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}).");
        }

        if (Lists(result.Result?.PermanentBounces, to))
        {
            logger.LogWarning("Cloudflare reported {Recipient} as a permanent bounce; not retried.", MaskAddress(to));
            throw new ExternalEmailPermanentFailureException("recipient_bounced", "The recipient address bounced permanently.");
        }
        if (Lists(result.Result?.SuppressedRecipients, to))
        {
            logger.LogWarning("Cloudflare suppressed recipient {Recipient}; not retried.", MaskAddress(to));
            throw new ExternalEmailPermanentFailureException("recipient_suppressed", "The recipient is on the suppression list.");
        }
    }

    private static async Task<CloudflareSendResponse?> ReadCloudflareResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<CloudflareSendResponse>(cancellationToken: ct);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool Lists(IEnumerable<string>? recipients, string to) =>
        recipients?.Any(item => string.Equals(item?.Trim(), to.Trim(), StringComparison.OrdinalIgnoreCase)) == true;

    private static string MaskAddress(string? address) => ExternalEmailAddress.Mask(address);

    /// <summary>
    /// SMTP submission with STARTTLS. Gmail needs an app password (2-step verification on); the password
    /// comes from Vault. Authentication and bad-recipient errors are permanent; anything else is retried
    /// by the caller's outbox.
    /// </summary>
    private async Task SendSmtpAsync(EmailProviderOptions options, string to, string subject, string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.SmtpHost) || string.IsNullOrWhiteSpace(options.SmtpUsername) || string.IsNullOrWhiteSpace(options.From))
            throw new ExternalProviderNotConfiguredException("SMTP e-mail provider requires ExternalProviders:Email:SmtpHost, SmtpUsername and From.");
        if (string.IsNullOrWhiteSpace(options.ApiKeySecretPath))
            throw new ExternalProviderNotConfiguredException("SMTP e-mail provider requires the password's Vault path (ApiKeySecretPath).");
        var password = await secrets.GetAsync(options.ApiKeySecretPath, options.ApiKeySecretKey, ct);
        if (string.IsNullOrWhiteSpace(password))
            throw new ExternalProviderNotConfiguredException("SMTP password is missing from Vault.");

        using var message = new System.Net.Mail.MailMessage(options.From, to, subject, body)
        {
            BodyEncoding = System.Text.Encoding.UTF8,
            SubjectEncoding = System.Text.Encoding.UTF8,
        };
#pragma warning disable SYSLIB0021, CS0618 // SmtpClient: adequate for plain-text transactional mail over STARTTLS.
        using var client = new System.Net.Mail.SmtpClient(options.SmtpHost.Trim(), options.SmtpPort)
        {
            EnableSsl = true,
            DeliveryMethod = System.Net.Mail.SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Credentials = new System.Net.NetworkCredential(options.SmtpUsername.Trim(), password),
            Timeout = 30_000,
        };
#pragma warning restore SYSLIB0021, CS0618
        try
        {
            await client.SendMailAsync(message, ct);
        }
        catch (System.Net.Mail.SmtpFailedRecipientException ex)
        {
            throw new ExternalEmailPermanentFailureException("recipient_rejected", ex.Message);
        }
        catch (System.Net.Mail.SmtpException ex) when (ex.StatusCode is System.Net.Mail.SmtpStatusCode.MustIssueStartTlsFirst
                                                           or System.Net.Mail.SmtpStatusCode.ClientNotPermitted)
        {
            logger.LogWarning("SMTP provider refused the login or TLS: {Status}", ex.StatusCode);
            throw new ExternalEmailPermanentFailureException("smtp_auth_failed", ex.Message);
        }
    }

    internal static async Task AddApiKeyAsync(HttpRequestMessage request, string path, string key, IVaultSecretProvider secrets, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ExternalProviderNotConfiguredException("External provider API key Vault path is required.");
        var secret = await secrets.GetAsync(path, key, ct);
        if (string.IsNullOrWhiteSpace(secret)) throw new ExternalProviderNotConfiguredException("External provider API key is missing from Vault.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
    }

    private sealed class CloudflareSendResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("success")]
        public bool Success { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("errors")]
        public List<CloudflareError>? Errors { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("result")]
        public CloudflareSendResult? Result { get; set; }
    }

    private sealed class CloudflareError
    {
        [System.Text.Json.Serialization.JsonPropertyName("code")]
        public int Code { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("message")]
        public string? Message { get; set; }
    }

    private sealed class CloudflareSendResult
    {
        [System.Text.Json.Serialization.JsonPropertyName("message_id")]
        public string? MessageId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("delivered")]
        public List<string>? Delivered { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("permanent_bounces")]
        public List<string>? PermanentBounces { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("queued")]
        public List<string>? Queued { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("suppressed_recipients")]
        public List<string>? SuppressedRecipients { get; set; }
    }
}

internal sealed class HttpSmsSender(
    IHttpClientFactory clients,
    IVaultSecretProvider secrets,
    IOptions<SmsProviderOptions> settings,
    ILogger<HttpSmsSender> logger) : ISmsSender
{
    public async Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken = default)
    {
        var options = settings.Value;
        if (!options.Enabled || options.Provider.Equals("noop", StringComparison.OrdinalIgnoreCase)) return;
        if (!options.Provider.Equals("http", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint))
            throw new InvalidOperationException("External SMS provider is not configured with a valid HTTP endpoint.");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { to = phoneNumber, message, senderId = options.SenderId })
        };
        await HttpExternalEmailSender.AddApiKeyAsync(request, options.ApiKeySecretPath, options.ApiKeySecretKey, secrets, cancellationToken);
        using var response = await clients.CreateClient("external-sms").SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("External SMS provider failed with status {StatusCode}", (int)response.StatusCode);
            throw new HttpRequestException($"External SMS provider failed with {(int)response.StatusCode}.");
        }
    }
}

internal sealed class FirebasePushSender(
    IHttpClientFactory clients,
    IVaultSecretProvider secrets,
    IOptions<FirebaseProviderOptions> settings) : IFirebasePushSender
{
    public Task SendAsync(string deviceToken, string title, string body, CancellationToken cancellationToken = default) =>
        SendAsync(deviceToken, title, body, null, cancellationToken);

    public async Task SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken cancellationToken = default)
    {
        var options = settings.Value;
        if (!options.Enabled) return;
        var credentialsJson = options.CredentialsJson;
        if (string.IsNullOrWhiteSpace(credentialsJson) && !string.IsNullOrWhiteSpace(options.CredentialsSecretPath))
            credentialsJson = await secrets.GetAsync(options.CredentialsSecretPath, options.CredentialsSecretKey, cancellationToken);
        if (string.IsNullOrWhiteSpace(credentialsJson)) throw new InvalidOperationException("Firebase credentials are not configured.");
        using var credentials = JsonDocument.Parse(credentialsJson);
        var root = credentials.RootElement;
        var projectId = root.GetProperty("project_id").GetString()!;
        var clientEmail = root.GetProperty("client_email").GetString()!;
        var privateKey = root.GetProperty("private_key").GetString()!;
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(privateKey);
        var now = DateTime.UtcNow;
        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(clientEmail, "https://oauth2.googleapis.com/token", new[]
        {
            new System.Security.Claims.Claim("scope", "https://www.googleapis.com/auth/firebase.messaging"),
            new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Iat, new DateTimeOffset(now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), System.Security.Claims.ClaimValueTypes.Integer64)
        }, now, now.AddMinutes(5), new Microsoft.IdentityModel.Tokens.SigningCredentials(
            // The RSA instance is disposed after this call; a cached signature provider for the
            // same key would make the next push fail with ObjectDisposedException.
            new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa)
            {
                CryptoProviderFactory = new Microsoft.IdentityModel.Tokens.CryptoProviderFactory { CacheSignatureProviders = false }
            },
            Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "token") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(jwt) }) };
        using var tokenResponse = await clients.CreateClient("firebase-oauth").SendAsync(tokenRequest, cancellationToken);
        tokenResponse.EnsureSuccessStatusCode();
        using var tokenJson = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(cancellationToken));
        var accessToken = tokenJson.RootElement.GetProperty("access_token").GetString()!;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(projectId)}/messages:send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = data is { Count: > 0 }
            ? JsonContent.Create(new { message = new { token = deviceToken, notification = new { title, body }, data, android = new { notification = new { channel_id = "his_hope_default", sound = "default" } } } })
            : JsonContent.Create(new { message = new { token = deviceToken, notification = new { title, body }, android = new { notification = new { channel_id = "his_hope_default", sound = "default" } } } });
        using var response = await clients.CreateClient("firebase-messaging").SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
