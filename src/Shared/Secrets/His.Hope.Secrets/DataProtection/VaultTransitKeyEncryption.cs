using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace His.Hope.Secrets.DataProtection;

/// <summary>How new Data Protection keys are encrypted at rest.</summary>
public enum DataProtectionKeyEncryptionMode
{
    /// <summary>New keys are stored as before (unencrypted XML). Default.</summary>
    Off,

    /// <summary>New keys are encrypted with a Vault transit key before they are persisted.</summary>
    VaultTransit
}

/// <summary>
/// <c>DataProtection:KeyEncryption</c>. Decryption of keys that were encrypted with Vault
/// transit works in every mode; <see cref="Mode"/> only controls how NEW keys are written.
/// </summary>
public sealed class DataProtectionKeyEncryptionOptions
{
    public const string SectionName = "DataProtection:KeyEncryption";
    public const string DefaultTransitKeyName = "his-hope-dataprotection";

    public DataProtectionKeyEncryptionMode Mode { get; set; } = DataProtectionKeyEncryptionMode.Off;

    /// <summary>Vault transit key used to encrypt new keys (mount = <c>Vault:TransitMount</c>).</summary>
    public string TransitKeyName { get; set; } = DefaultTransitKeyName;

    /// <summary>Upper bound for one transit call; key ring reads are synchronous in Data Protection.</summary>
    public int TimeoutSeconds { get; set; } = 15;
}

/// <summary>
/// The persisted form of an encrypted key. The element and attribute names, and the
/// decryptor's type name stored next to it by Data Protection, are part of the stored
/// key ring: renaming any of them makes already-encrypted keys unreadable.
/// </summary>
internal static class VaultTransitKeyXml
{
    public static readonly XNamespace Namespace = "urn:his-hope:dataprotection:vault-transit:v1";
    public static readonly XName Root = Namespace + "encryptedKey";
    public static readonly XName Ciphertext = Namespace + "ciphertext";
    public const string KeyNameAttribute = "transitKey";

    public static TimeSpan Timeout(int seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 120));
}

/// <summary>Encrypts a new key's secret XML with Vault transit.</summary>
public sealed class VaultTransitXmlEncryptor : IXmlEncryptor
{
    private readonly IVaultTransitClient _transit;
    private readonly string _keyName;
    private readonly TimeSpan _timeout;
    private readonly ILogger _logger;

    public VaultTransitXmlEncryptor(IVaultTransitClient transit, string keyName, TimeSpan timeout, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(transit);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        _transit = transit;
        _keyName = keyName;
        _timeout = timeout;
        _logger = logger ?? NullLogger.Instance;
    }

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        ArgumentNullException.ThrowIfNull(plaintextElement);

        var plaintext = Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        string ciphertext;
        try
        {
            using var cancellation = new CancellationTokenSource(_timeout);
            // Data Protection's encryptor contract is synchronous. This runs once per new key
            // (every ~90 days), never per request; Task.Run keeps it off any captured context.
            ciphertext = Task.Run(() => _transit.EncryptAsync(_keyName, plaintext, cancellation.Token), cancellation.Token)
                .GetAwaiter().GetResult();
        }
        finally
        {
            Array.Clear(plaintext);
        }

        _logger.LogInformation("Encrypted a new Data Protection key with Vault transit key {TransitKey}.", _keyName);
        var element = new XElement(VaultTransitKeyXml.Root,
            new XAttribute(VaultTransitKeyXml.KeyNameAttribute, _keyName),
            new XComment(" This key is encrypted with Vault transit. "),
            new XElement(VaultTransitKeyXml.Ciphertext, ciphertext));
        return new EncryptedXmlInfo(element, typeof(VaultTransitXmlDecryptor));
    }
}

/// <summary>
/// Decrypts keys written by <see cref="VaultTransitXmlEncryptor"/>. Data Protection creates it
/// by the type name stored in the key XML, through its <see cref="IServiceProvider"/>
/// constructor, so it works in every service that references this assembly and registers
/// the Vault client — whatever <see cref="DataProtectionKeyEncryptionOptions.Mode"/> is.
/// </summary>
public sealed class VaultTransitXmlDecryptor : IXmlDecryptor
{
    private readonly IServiceProvider _services;

    // The only constructor on purpose: Data Protection's activator looks for exactly this one.
    public VaultTransitXmlDecryptor(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public XElement Decrypt(XElement encryptedElement)
    {
        ArgumentNullException.ThrowIfNull(encryptedElement);

        if (encryptedElement.Name != VaultTransitKeyXml.Root)
            throw new InvalidOperationException("The Data Protection key is not a Vault transit encrypted key.");
        var keyName = (string?)encryptedElement.Attribute(VaultTransitKeyXml.KeyNameAttribute);
        var ciphertext = (string?)encryptedElement.Element(VaultTransitKeyXml.Ciphertext);
        if (string.IsNullOrWhiteSpace(keyName) || string.IsNullOrWhiteSpace(ciphertext))
            throw new InvalidOperationException("The Vault transit encrypted Data Protection key is incomplete.");

        var transit = _services.GetService<IVaultTransitClient>()
            ?? throw new InvalidOperationException(
                "A Data Protection key is encrypted with Vault transit, but this service has no Vault client. " +
                "Call UseHisHopeKeyEncryption on its Data Protection builder and configure Vault.");
        var options = _services.GetService<IOptions<DataProtectionKeyEncryptionOptions>>()?.Value
            ?? new DataProtectionKeyEncryptionOptions();

        using var cancellation = new CancellationTokenSource(VaultTransitKeyXml.Timeout(options.TimeoutSeconds));
        var plaintext = Task.Run(() => transit.DecryptAsync(keyName, ciphertext, cancellation.Token), cancellation.Token)
            .GetAwaiter().GetResult();
        try
        {
            return XElement.Parse(Encoding.UTF8.GetString(plaintext));
        }
        finally
        {
            Array.Clear(plaintext);
        }
    }
}
