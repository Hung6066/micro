using System.Security.Cryptography;
using FluentAssertions;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.Infrastructure.Tests;

public sealed class AuditIntegrityKeyringTests
{
    [Fact]
    public void Default_configuration_keeps_the_legacy_scheme()
    {
        var keyring = AuditIntegrityKeyring.FromConfiguration(Build(new()));

        keyring.Mode.Should().Be(AuditIntegrityMode.Sha256);
        keyring.ActiveKey.Should().BeNull();
        keyring.Resolve("anything").Should().BeNull();
    }

    [Fact]
    public void Keys_are_loaded_in_sha256_mode_for_verification_without_signing()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var keyring = AuditIntegrityKeyring.FromConfiguration(Build(new()
        {
            ["Audit:Integrity:KeyId"] = "audit-v1",
            ["Audit:Integrity:Key"] = Convert.ToBase64String(key)
        }));

        keyring.ActiveKey.Should().BeNull();
        keyring.Resolve("audit-v1").Should().Equal(key);
    }

    [Fact]
    public void Hmac_mode_uses_the_active_key_and_keeps_previous_keys_for_rotation()
    {
        var active = RandomNumberGenerator.GetBytes(32);
        var previous = RandomNumberGenerator.GetBytes(32);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Convert.ToBase64String(active) + "\n");
            var keyring = AuditIntegrityKeyring.FromConfiguration(Build(new()
            {
                ["Audit:Integrity:Mode"] = "hmac",
                ["Audit:Integrity:KeyId"] = "audit-v2",
                ["Audit:Integrity:KeyPath"] = path,
                ["Audit:Integrity:PreviousKeys:0:KeyId"] = "audit-v1",
                ["Audit:Integrity:PreviousKeys:0:Key"] = Convert.ToBase64String(previous)
            }));

            keyring.Mode.Should().Be(AuditIntegrityMode.Hmac);
            keyring.ActiveKey!.Value.KeyId.Should().Be("audit-v2");
            keyring.ActiveKey!.Value.Key.Should().Equal(active);
            keyring.Resolve("audit-v1").Should().Equal(previous);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Hmac", null, null)]
    [InlineData("Hmac", "audit-v1", null)]
    [InlineData("Sha512", null, null)]
    [InlineData(null, "audit-v1", "c2hvcnQ=")]
    [InlineData(null, null, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public void Misconfiguration_fails_fast(string? mode, string? keyId, string? key)
    {
        var act = () => AuditIntegrityKeyring.FromConfiguration(Build(new()
        {
            ["Audit:Integrity:Mode"] = mode,
            ["Audit:Integrity:KeyId"] = keyId,
            ["Audit:Integrity:Key"] = key
        }));

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Duplicate_key_ids_are_rejected()
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var act = () => AuditIntegrityKeyring.FromConfiguration(Build(new()
        {
            ["Audit:Integrity:KeyId"] = "audit-v1",
            ["Audit:Integrity:Key"] = key,
            ["Audit:Integrity:PreviousKeys:0:KeyId"] = "audit-v1",
            ["Audit:Integrity:PreviousKeys:0:Key"] = key
        }));

        act.Should().Throw<InvalidOperationException>().WithMessage("*twice*");
    }

    [Fact]
    public async Task DbContext_links_new_rows_with_the_registered_keyring()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var services = new ServiceCollection();
        services.AddSingleton<IAuditIntegrityKeyring>(new AuditIntegrityKeyring(
            AuditIntegrityMode.Hmac, "audit-v1", new Dictionary<string, byte[]> { ["audit-v1"] = key }));
        var databaseName = $"audit-hmac-{Guid.NewGuid():N}";
        services.AddDbContext<IdentityDbContext>(options => options.UseInMemoryDatabase(databaseName));
        await using var provider = services.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.AuditLogs.Add(new AuditLog { UserId = "u1", Action = "READ", ResourceType = "Patient" });
            await db.SaveChangesAsync();
            db.AuditLogs.Add(new AuditLog { UserId = "u2", Action = "READ", ResourceType = "Patient" });
            await db.SaveChangesAsync();
        }

        await using var verify = provider.CreateAsyncScope();
        var rows = await verify.ServiceProvider.GetRequiredService<IdentityDbContext>().AuditLogs
            .OrderBy(entry => entry.IntegritySequence).ToListAsync();
        rows.Should().OnlyContain(entry => entry.IntegrityKeyId == "audit-v1");
        AuditLogIntegrity.VerifyChainDetailed(rows, id => id == "audit-v1" ? key : null, rejectSchemeDowngrade: true)
            .IsValid.Should().BeTrue();
        AuditLogIntegrity.VerifyChain(rows).Should().BeFalse("HMAC rows do not verify without the key");
    }

    [Fact]
    public async Task DbContext_without_a_registered_keyring_keeps_the_legacy_link()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase($"audit-legacy-{Guid.NewGuid():N}").Options);
        db.AuditLogs.Add(new AuditLog { UserId = "u1", Action = "READ", ResourceType = "Patient" });
        await db.SaveChangesAsync();

        var row = await db.AuditLogs.SingleAsync();
        row.IntegrityKeyId.Should().BeNull();
        AuditLogIntegrity.VerifyChain([row]).Should().BeTrue();
    }

    private static IConfiguration Build(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
