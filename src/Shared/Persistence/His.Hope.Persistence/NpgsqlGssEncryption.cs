using System.Data.Common;
using Npgsql;

namespace His.Hope.Persistence;

/// <summary>
/// Npgsql 9+ defaults to <c>Gss Encryption Mode=Prefer</c>, so every new physical connection first
/// tries to load the native GSSAPI library. The chiseled runtime images do not ship
/// libgssapi_krb5, and the platform Postgres never uses Kerberos (TLS verify-full plus a client
/// certificate), so each attempt only logs a "Cannot load library" error. Turning GSS encryption
/// off skips that attempt. A value set explicitly in the connection string is left alone.
/// </summary>
public static class NpgsqlGssEncryption
{
    public static NpgsqlConnectionStringBuilder DisableGssEncryptionUnlessSet(
        this NpgsqlConnectionStringBuilder builder, string? originalConnectionString)
    {
        if (!IsSetExplicitly(originalConnectionString))
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        return builder;
    }

    private static bool IsSetExplicitly(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Contains("://", StringComparison.Ordinal))
            return false;
        try
        {
            var parsed = new DbConnectionStringBuilder { ConnectionString = connectionString };
            return parsed.Keys.Cast<string>().Any(key =>
                string.Equals(key.Replace(" ", string.Empty), "GssEncryptionMode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "gssencmode", StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
