namespace His.Hope.ServiceDefaults;

public sealed class EmailProviderOptions
{
    public const string SectionName = "ExternalProviders:Email";
    public const string NoopProvider = "noop";
    public const string HttpProvider = "http";
    public const string CloudflareProvider = "cloudflare";
    /// <summary>SMTP with STARTTLS (e.g. Gmail: smtp.gmail.com:587 with an app password).</summary>
    public const string SmtpProvider = "smtp";

    public bool Enabled { get; set; }
    /// <summary>noop (default, drops nothing because nothing is sent), http or cloudflare.</summary>
    public string Provider { get; set; } = NoopProvider;
    /// <summary>http: the send URL. cloudflare: optional override of the Cloudflare API URL (tests).</summary>
    public string Endpoint { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    /// <summary>cloudflare: the Cloudflare account id of the Email Sending zone.</summary>
    public string AccountId { get; set; } = string.Empty;
    public string ApiKeySecretPath { get; set; } = string.Empty;
    public string ApiKeySecretKey { get; set; } = "api_key";

    /// <summary>smtp: server host, e.g. smtp.gmail.com.</summary>
    public string SmtpHost { get; set; } = string.Empty;
    /// <summary>smtp: submission port with STARTTLS (587).</summary>
    public int SmtpPort { get; set; } = 587;
    /// <summary>smtp: login name (the mailbox address for Gmail). The password is read from Vault
    /// at <see cref="ApiKeySecretPath"/> / <see cref="ApiKeySecretKey"/>, never from configuration.</summary>
    public string SmtpUsername { get; set; } = string.Empty;

    /// <summary>True when a real provider is selected; false means mail is not delivered.</summary>
    public bool DeliversMail =>
        Enabled && !string.Equals(Provider?.Trim(), NoopProvider, StringComparison.OrdinalIgnoreCase);
}

public sealed class SmsProviderOptions
{
    public const string SectionName = "ExternalProviders:Sms";
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "noop";
    public string Endpoint { get; set; } = string.Empty;
    public string SenderId { get; set; } = string.Empty;
    public string ApiKeySecretPath { get; set; } = string.Empty;
    public string ApiKeySecretKey { get; set; } = "api_key";
}

public sealed class FirebaseProviderOptions
{
    public const string SectionName = "ExternalProviders:Firebase";
    public bool Enabled { get; set; }
    public string CredentialsJson { get; set; } = string.Empty;
    public string CredentialsFile { get; set; } = string.Empty;
    public string CredentialsSecretPath { get; set; } = string.Empty;
    public string CredentialsSecretKey { get; set; } = "credentials_json";
}

public sealed class PaymentProviderOptions
{
    public const string SectionName = "ExternalProviders:Payment";
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "not-configured";
    public string Endpoint { get; set; } = string.Empty;
    public string ApiKeySecretPath { get; set; } = string.Empty;
    public string ApiKeySecretKey { get; set; } = "api_key";
}

public sealed class ShipmentProviderOptions
{
    public const string SectionName = "ExternalProviders:Shipment";
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "not-configured";
    public string Endpoint { get; set; } = string.Empty;
    public string ApiKeySecretPath { get; set; } = string.Empty;
    public string ApiKeySecretKey { get; set; } = "api_key";
    public string WebhookSecretPath { get; set; } = string.Empty;
    public string WebhookSecretKey { get; set; } = "webhook_secret";
}
