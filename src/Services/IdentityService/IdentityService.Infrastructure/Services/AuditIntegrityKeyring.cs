using His.Hope.IdentityService.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Infrastructure.Services;

/// <summary>How new audit rows are linked into the integrity chain.</summary>
public enum AuditIntegrityMode
{
    /// <summary>Legacy unkeyed SHA-256 link (default; unchanged behaviour).</summary>
    Sha256,

    /// <summary>HMAC-SHA256 with the active key; the row records the key id.</summary>
    Hmac
}

/// <summary>
/// Audit chain keys. Configuration (<c>Audit:Integrity</c>):
/// <list type="bullet">
/// <item><c>Mode</c>: <c>Sha256</c> (default) or <c>Hmac</c> — only affects NEW rows.</item>
/// <item><c>KeyId</c> + <c>KeyPath</c> (file materialized from Vault, e.g. the Vault agent or CSI
/// driver) or <c>Key</c> (base64, e.g. injected from Vault into the environment): the active key.</item>
/// <item><c>PreviousKeys:N:KeyId</c> + <c>KeyPath</c>/<c>Key</c>: retired keys kept for verification.</item>
/// </list>
/// Keys are at least 32 bytes; a key file holds base64 text or the raw bytes. Keys are always
/// loaded when configured, so the verifier can check HMAC rows even while Mode is Sha256
/// (for example after rolling back the mode).
/// </summary>
public interface IAuditIntegrityKeyring
{
    AuditIntegrityMode Mode { get; }

    /// <summary>The key new rows are signed with, or null in <see cref="AuditIntegrityMode.Sha256"/>.</summary>
    (string KeyId, byte[] Key)? ActiveKey { get; }

    /// <summary>Key bytes for <paramref name="keyId"/>, or null when unknown.</summary>
    byte[]? Resolve(string keyId);
}

public sealed class AuditIntegrityKeyring : IAuditIntegrityKeyring
{
    public const string SectionName = "Audit:Integrity";
    private readonly Dictionary<string, byte[]> _keys;

    public AuditIntegrityKeyring(AuditIntegrityMode mode, string? activeKeyId, IReadOnlyDictionary<string, byte[]> keys)
    {
        _keys = new Dictionary<string, byte[]>(keys, StringComparer.Ordinal);
        Mode = mode;
        if (mode == AuditIntegrityMode.Hmac)
        {
            if (string.IsNullOrWhiteSpace(activeKeyId) || !_keys.TryGetValue(activeKeyId, out var active))
                throw new InvalidOperationException(
                    "Audit:Integrity:Mode=Hmac requires Audit:Integrity:KeyId and its key (KeyPath or Key).");
            ActiveKey = (activeKeyId, active);
        }
    }

    public AuditIntegrityMode Mode { get; }

    public (string KeyId, byte[] Key)? ActiveKey { get; }

    public byte[]? Resolve(string keyId) => _keys.TryGetValue(keyId, out var key) ? key : null;

    /// <summary>The unchanged default: no keys, legacy SHA-256 links.</summary>
    public static AuditIntegrityKeyring Legacy { get; } =
        new(AuditIntegrityMode.Sha256, null, new Dictionary<string, byte[]>());

    public static AuditIntegrityKeyring FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);

        var modeValue = section["Mode"];
        AuditIntegrityMode mode;
        if (string.IsNullOrWhiteSpace(modeValue))
            mode = AuditIntegrityMode.Sha256;
        else if (!Enum.TryParse(modeValue.Trim(), ignoreCase: true, out mode) || !Enum.IsDefined(mode))
            throw new InvalidOperationException("Audit:Integrity:Mode must be Sha256 or Hmac.");

        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var activeKeyId = Clean(section["KeyId"]);
        AddKey(keys, activeKeyId, section, "Audit:Integrity");
        var index = 0;
        foreach (var previous in section.GetSection("PreviousKeys").GetChildren())
            AddKey(keys, Clean(previous["KeyId"]), previous, $"Audit:Integrity:PreviousKeys:{index++}");

        return new AuditIntegrityKeyring(mode, activeKeyId, keys);
    }

    private static void AddKey(Dictionary<string, byte[]> keys, string? keyId, IConfigurationSection section, string label)
    {
        var key = LoadKey(Clean(section["KeyPath"]), Clean(section["Key"]), label);
        if (key is null)
            return;
        if (keyId is null)
            throw new InvalidOperationException($"{label} has a key but no KeyId.");
        if (keyId.Length > AuditLogIntegrity.MaxKeyIdLength)
            throw new InvalidOperationException($"{label}:KeyId is longer than {AuditLogIntegrity.MaxKeyIdLength} characters.");
        if (!keys.TryAdd(keyId, key))
            throw new InvalidOperationException($"Audit integrity key id '{keyId}' is configured twice.");
    }

    private static byte[]? LoadKey(string? path, string? inline, string label)
    {
        byte[]? key = null;
        if (path is not null)
        {
            if (!File.Exists(path))
                throw new InvalidOperationException($"{label}:KeyPath points to a missing file.");
            var raw = File.ReadAllBytes(path);
            key = TryBase64(System.Text.Encoding.UTF8.GetString(raw).Trim()) ?? raw;
        }
        else if (inline is not null)
        {
            key = TryBase64(inline)
                ?? throw new InvalidOperationException($"{label}:Key must be base64.");
        }

        if (key is not null && key.Length < 32)
            throw new InvalidOperationException($"{label} must be at least 32 bytes.");
        return key;
    }

    private static byte[]? TryBase64(string value)
    {
        try
        {
            return value.Length == 0 ? null : Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ${...} placeholders from configuration templates mean "not configured".
    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || (value.StartsWith("${", StringComparison.Ordinal) && value.EndsWith('}'))
            ? null
            : value.Trim();
}
