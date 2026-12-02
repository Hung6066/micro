using His.Hope.Secrets;
using His.Hope.Secrets.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Builder extension next to the framework's own (ProtectKeysWith...), so every service that
// already imports Microsoft.AspNetCore.DataProtection can call it without another using.
namespace Microsoft.AspNetCore.DataProtection;

public static class DataProtectionKeyEncryptionExtensions
{
    /// <summary>
    /// Adds Vault transit encryption at rest for the key ring. Always makes encrypted keys
    /// readable (registers the Vault client if the service has none); encrypts NEW keys only
    /// when <c>DataProtection:KeyEncryption:Mode</c> is <c>VaultTransit</c>. Keys that already
    /// exist are not rewritten and stay readable as they are.
    /// </summary>
    public static IDataProtectionBuilder UseHisHopeKeyEncryption(
        this IDataProtectionBuilder builder,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        var services = builder.Services;
        services.AddOptions<DataProtectionKeyEncryptionOptions>()
            .Bind(configuration.GetSection(DataProtectionKeyEncryptionOptions.SectionName));
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IVaultTransitClient)))
            services.AddHisHopeVault(configuration);

        var options = configuration.GetSection(DataProtectionKeyEncryptionOptions.SectionName)
            .Get<DataProtectionKeyEncryptionOptions>() ?? new DataProtectionKeyEncryptionOptions();
        if (options.Mode != DataProtectionKeyEncryptionMode.VaultTransit)
            return builder;

        if (string.IsNullOrWhiteSpace(options.TransitKeyName))
            throw new InvalidOperationException(
                $"{DataProtectionKeyEncryptionOptions.SectionName}:TransitKeyName is required when Mode is VaultTransit.");

        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(provider =>
            new ConfigureOptions<KeyManagementOptions>(management =>
            {
                if (management.XmlEncryptor is not null)
                    throw new InvalidOperationException(
                        "DataProtection:KeyEncryption:Mode=VaultTransit cannot be combined with another key encryptor (for example ProtectKeysWithCertificate).");
                management.XmlEncryptor = new VaultTransitXmlEncryptor(
                    provider.GetRequiredService<IVaultTransitClient>(),
                    options.TransitKeyName,
                    TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)),
                    provider.GetService<ILoggerFactory>()?.CreateLogger<VaultTransitXmlEncryptor>());
            }));
        return builder;
    }
}
