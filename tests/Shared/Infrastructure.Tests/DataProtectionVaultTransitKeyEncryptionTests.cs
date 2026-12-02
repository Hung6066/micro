using System.Text;
using System.Xml.Linq;
using FluentAssertions;
using His.Hope.Secrets;
using His.Hope.Secrets.DataProtection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.Infrastructure.Tests;

/// <summary>
/// Key ring encryption at rest with Vault transit: every ring member reads encrypted keys,
/// only Mode=VaultTransit writes them, and keys written before stay readable.
/// </summary>
public sealed class DataProtectionVaultTransitKeyEncryptionTests
{
    [Fact]
    public void Off_mode_keeps_writing_unencrypted_keys()
    {
        var repository = new MemoryXmlRepository();
        var transit = new FakeTransit();
        using var provider = BuildProvider(repository, transit, mode: null);

        var protector = provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
        protector.Unprotect(protector.Protect("payload")).Should().Be("payload");

        var key = repository.GetAllElements().Single();
        key.Descendants(XName.Get("encryptedKey", "urn:his-hope:dataprotection:vault-transit:v1")).Should().BeEmpty();
        key.Descendants("masterKey").Should().ContainSingle();
        transit.EncryptCalls.Should().Be(0);
    }

    [Fact]
    public void VaultTransit_mode_encrypts_new_keys_and_an_off_mode_member_still_reads_them()
    {
        var repository = new MemoryXmlRepository();
        var transit = new FakeTransit();
        string protectedPayload;
        using (var writer = BuildProvider(repository, transit, mode: "VaultTransit"))
        {
            protectedPayload = writer.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("payload");
        }

        var stored = repository.GetAllElements().Single().ToString();
        stored.Should().Contain("urn:his-hope:dataprotection:vault-transit:v1");
        stored.Should().Contain("transitKey=\"identity-dp\"");
        stored.Should().NotContain("<masterKey", "the key material must only be stored encrypted");
        transit.EncryptCalls.Should().Be(1);

        using var reader = BuildProvider(repository, transit, mode: null);
        reader.GetRequiredService<IDataProtectionProvider>().CreateProtector("test")
            .Unprotect(protectedPayload).Should().Be("payload");
        transit.DecryptCalls.Should().BeGreaterThan(0);
        transit.LastDecryptKeyName.Should().Be("identity-dp");
    }

    [Fact]
    public void Existing_unencrypted_keys_stay_readable_after_enabling()
    {
        var repository = new MemoryXmlRepository();
        var transit = new FakeTransit();
        string protectedPayload;
        using (var before = BuildProvider(repository, transit, mode: null))
            protectedPayload = before.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("payload");

        using var after = BuildProvider(repository, transit, mode: "VaultTransit");
        after.GetRequiredService<IDataProtectionProvider>().CreateProtector("test")
            .Unprotect(protectedPayload).Should().Be("payload");
        transit.EncryptCalls.Should().Be(0, "the existing key is still current, so no new key is created");
    }

    [Fact]
    public void Tampered_ciphertext_is_not_accepted()
    {
        var transit = new FakeTransit();
        var services = new ServiceCollection().AddSingleton<IVaultTransitClient>(transit).BuildServiceProvider();
        var encrypted = new VaultTransitXmlEncryptor(transit, "identity-dp", TimeSpan.FromSeconds(5))
            .Encrypt(new XElement("secret", "value")).EncryptedElement;
        var ciphertext = encrypted.Descendants().Single(element => element.Name.LocalName == "ciphertext");
        ciphertext.Value = "fake:v1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("<tampered"));

        var decrypt = () => new VaultTransitXmlDecryptor(services).Decrypt(encrypted);

        decrypt.Should().Throw<Exception>();
    }

    [Fact]
    public void Decryptor_without_a_vault_client_explains_what_is_missing()
    {
        var transit = new FakeTransit();
        var encrypted = new VaultTransitXmlEncryptor(transit, "identity-dp", TimeSpan.FromSeconds(5))
            .Encrypt(new XElement("secret", "value")).EncryptedElement;

        var decrypt = () => new VaultTransitXmlDecryptor(new ServiceCollection().BuildServiceProvider()).Decrypt(encrypted);

        decrypt.Should().Throw<InvalidOperationException>().WithMessage("*UseHisHopeKeyEncryption*");
    }

    [Fact]
    public void Round_trip_restores_the_original_element()
    {
        var transit = new FakeTransit();
        var services = new ServiceCollection().AddSingleton<IVaultTransitClient>(transit).BuildServiceProvider();
        var original = new XElement("descriptor", new XAttribute("a", "1"), new XElement("value", "secret-material"));

        var info = new VaultTransitXmlEncryptor(transit, "identity-dp", TimeSpan.FromSeconds(5)).Encrypt(original);

        info.DecryptorType.Should().Be(typeof(VaultTransitXmlDecryptor));
        info.EncryptedElement.ToString().Should().NotContain("secret-material");
        XNode.DeepEquals(new VaultTransitXmlDecryptor(services).Decrypt(info.EncryptedElement), original).Should().BeTrue();
    }

    [Fact]
    public void VaultTransit_mode_requires_a_transit_key_name()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:KeyEncryption:Mode"] = "VaultTransit",
            ["DataProtection:KeyEncryption:TransitKeyName"] = " "
        }).Build();
        var services = new ServiceCollection().AddSingleton<IVaultTransitClient>(new FakeTransit());

        var act = () => services.AddDataProtection().UseHisHopeKeyEncryption(configuration);

        act.Should().Throw<InvalidOperationException>().WithMessage("*TransitKeyName*");
    }

    private static ServiceProvider BuildProvider(MemoryXmlRepository repository, FakeTransit transit, string? mode)
    {
        var values = new Dictionary<string, string?> { ["DataProtection:KeyEncryption:TransitKeyName"] = "identity-dp" };
        if (mode is not null)
            values["DataProtection:KeyEncryption:Mode"] = mode;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IVaultTransitClient>(transit);
        services.AddDataProtection()
            .SetApplicationName("His.Hope.IdentityService")
            .UseHisHopeKeyEncryption(configuration);
        services.Configure<KeyManagementOptions>(options => options.XmlRepository = repository);
        return services.BuildServiceProvider();
    }

    private sealed class MemoryXmlRepository : IXmlRepository
    {
        private readonly List<XElement> _elements = [];

        public IReadOnlyCollection<XElement> GetAllElements()
        {
            lock (_elements)
                return _elements.Select(element => new XElement(element)).ToArray();
        }

        public void StoreElement(XElement element, string friendlyName)
        {
            lock (_elements)
                _elements.Add(new XElement(element));
        }
    }

    /// <summary>Reversible stand-in for Vault transit that records its calls.</summary>
    private sealed class FakeTransit : IVaultTransitClient
    {
        public int EncryptCalls;
        public int DecryptCalls;
        public string? LastDecryptKeyName;

        public Task<VaultTransitKeyStatus> GetKeyStatusAsync(string keyName, CancellationToken ct = default) =>
            Task.FromResult(new VaultTransitKeyStatus(true, true, false, keyName, 1, null));

        public Task<string> EncryptAsync(string keyName, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default)
        {
            Interlocked.Increment(ref EncryptCalls);
            return Task.FromResult("fake:v1:" + Convert.ToBase64String(plaintext.ToArray()));
        }

        public Task<byte[]> DecryptAsync(string keyName, string ciphertext, CancellationToken ct = default)
        {
            Interlocked.Increment(ref DecryptCalls);
            LastDecryptKeyName = keyName;
            if (!ciphertext.StartsWith("fake:v1:", StringComparison.Ordinal))
                throw new HttpRequestException("invalid ciphertext");
            return Task.FromResult(Convert.FromBase64String(ciphertext["fake:v1:".Length..]));
        }
    }
}
