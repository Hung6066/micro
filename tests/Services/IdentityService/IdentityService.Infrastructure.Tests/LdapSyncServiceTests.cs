using System.Reflection;
using FluentAssertions;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace His.Hope.IdentityService.Infrastructure.Tests;

public sealed class LdapSyncServiceTests
{
    [Fact]
    public void Group_mapping_is_case_insensitive_and_deduplicated()
    {
        var method = typeof(LdapSyncService).GetMethod("MapGroupsToRoles", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var config = new LdapConfig
        {
            GroupRoleMapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Doctors"] = "Provider",
                ["Nurses"] = "Nurse"
            }
        };

        var result = (List<string>)method!.Invoke(null, [new[] { "CN=doctors", "CN=DOCTORS", "CN=nurses" }, config])!;

        Assert.Equal(new[] { "Provider", "Nurse" }, result);
    }

    [Fact]
    public void Ldap_filter_escaping_blocks_wildcards_and_injection_delimiters()
    {
        var method = typeof(LdapSyncService).GetMethod("EscapeFilterValue", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var escaped = (string)method!.Invoke(null, ["a\\b*(c)\0"])!;

        Assert.Equal("a\\5cb\\2a\\28c\\29\\00", escaped);
    }

    [Fact]
    public void Disabled_default_ldap_configuration_fails_validation_closed()
    {
        var method = typeof(LdapSyncService).GetMethod("Validate", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var config = new LdapConfig { Enabled = true };

        var exception = Assert.Throws<TargetInvocationException>(() => method!.Invoke(null, [config]));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public async Task Provision_new_user_maps_profile_and_roles()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var runtime = new ExternalIdentityProviderRuntime(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(), db);
        var manager = Manager();
        manager.Setup(x => x.FindByNameAsync("directory-user")).ReturnsAsync((User?)null);
        manager.Setup(x => x.FindByEmailAsync("directory@example.test")).ReturnsAsync((User?)null);
        manager.Setup(x => x.CreateAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetRolesAsync(It.IsAny<User>())).ReturnsAsync([]);
        manager.Setup(x => x.AddToRoleAsync(It.IsAny<User>(), It.IsAny<string>())).ReturnsAsync(IdentityResult.Success);

        var result = await new LdapSyncService(runtime, manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker())
            .ProvisionUserAsync(new LdapUserProfile("directory-user", "directory@example.test", "Directory", "User", ["CN=Doctors"], true, "CN=directory-user"));

        result.UserName.Should().Be("directory-user");
        result.EmailConfirmed.Should().BeTrue();
        result.FirstName.Should().Be("Directory");
        manager.Verify(x => x.AddToRoleAsync(It.IsAny<User>(), "Provider"), Times.Once);
    }

    [Fact]
    public async Task Provision_existing_user_updates_and_removes_non_provider_roles()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var runtime = new ExternalIdentityProviderRuntime(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(), db);
        var existing = new User { UserName = "directory-user", Email = "old@example.test", IsActive = false };
        var manager = Manager();
        manager.Setup(x => x.FindByNameAsync("directory-user")).ReturnsAsync(existing);
        manager.Setup(x => x.GetRolesAsync(existing)).ReturnsAsync(["Nurse", "Provider"]);
        manager.Setup(x => x.UpdateAsync(existing)).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.RemoveFromRoleAsync(existing, "Nurse")).ReturnsAsync(IdentityResult.Success);

        await new LdapSyncService(runtime, manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker())
            .ProvisionUserAsync(new LdapUserProfile("directory-user", "new@example.test", "Updated", "User", ["CN=Doctors"], true, "CN=directory-user"));

        existing.Email.Should().Be("new@example.test");
        // The directory must never re-enable an account that was disabled locally.
        existing.IsActive.Should().BeFalse();
        manager.Verify(x => x.AddLoginAsync(existing, It.Is<UserLoginInfo>(login => login.LoginProvider == "Ldap")), Times.Once);
        manager.Verify(x => x.RemoveFromRoleAsync(existing, "Nurse"), Times.Once);
        manager.Verify(x => x.RemoveFromRoleAsync(existing, "Provider"), Times.Never);
    }

    [Fact]
    public async Task Provision_by_email_reuses_existing_user_when_directory_name_is_new()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var runtime = Runtime(db);
        var existing = new User { UserName = "old-directory-name", Email = "directory@example.test" };
        var manager = Manager();
        manager.Setup(x => x.FindByNameAsync("new-directory-name")).ReturnsAsync((User?)null);
        manager.Setup(x => x.FindByEmailAsync("directory@example.test")).ReturnsAsync(existing);
        manager.Setup(x => x.UpdateAsync(existing)).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetRolesAsync(existing)).ReturnsAsync([]);
        manager.Setup(x => x.AddToRoleAsync(existing, "Provider")).ReturnsAsync(IdentityResult.Success);

        var result = await new LdapSyncService(runtime, manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker())
            .ProvisionUserAsync(new LdapUserProfile(
                "new-directory-name", "directory@example.test", "Directory", "User", ["CN=Doctors"], true, "CN=user"));

        result.Should().BeSameAs(existing);
        existing.FirstName.Should().Be("Directory");
        manager.Verify(x => x.CreateAsync(It.IsAny<User>()), Times.Never);
        manager.Verify(x => x.UpdateAsync(existing), Times.Once);
    }

    [Fact]
    public async Task Provision_throws_when_identity_store_rejects_new_user()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var manager = Manager();
        manager.Setup(x => x.FindByNameAsync("directory-user")).ReturnsAsync((User?)null);
        manager.Setup(x => x.FindByEmailAsync("directory@example.test")).ReturnsAsync((User?)null);
        manager.Setup(x => x.CreateAsync(It.IsAny<User>()))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Code = "duplicate" }));

        var act = () => new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker())
            .ProvisionUserAsync(new LdapUserProfile(
                "directory-user", "directory@example.test", null, null, null, true, "CN=user"));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Unable to provision LDAP user.");
        manager.Verify(x => x.GetRolesAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Sync_disabled_configuration_exits_without_connecting()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var runtime = new ExternalIdentityProviderRuntime(
            new ConfigurationBuilder().AddInMemoryCollection().Build(), db);
        var manager = Manager();

        await new LdapSyncService(runtime, manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker()).SyncAsync();

        manager.Verify(x => x.CreateAsync(It.IsAny<User>()), Times.Never);
        manager.Verify(x => x.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Sync_enabled_configuration_contains_connection_errors_without_throwing()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ldap:Enabled"] = "true",
            ["Ldap:Server"] = "127.0.0.1",
            ["Ldap:Port"] = "1",
            ["Ldap:BindDn"] = "cn=service",
            ["Ldap:BindPassword"] = "secret",
            ["Ldap:SearchBase"] = "dc=example,dc=test",
            ["Ldap:UseSsl"] = "true"
        }).Build();
        var manager = Manager();

        var act = () => new LdapSyncService(
            new ExternalIdentityProviderRuntime(configuration, db),
            manager.Object,
            NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker()).SyncAsync();

        await act.Should().NotThrowAsync();
        manager.Verify(x => x.CreateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task DeactivateMissingUsers_deactivates_confirmed_users_not_seen_in_directory()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var missing = new User { UserName = "missing", EmailConfirmed = true, IsActive = true };
        var present = new User { UserName = "present", EmailConfirmed = true, IsActive = true };
        var unconfirmed = new User { UserName = "unconfirmed", EmailConfirmed = false, IsActive = true };
        // A local account (break-glass admin, SAML, SCIM) that the directory never knew.
        var localAdmin = new User { UserName = "local-admin", EmailConfirmed = true, IsActive = true };
        db.Users.AddRange(missing, present, unconfirmed, localAdmin);
        await db.SaveChangesAsync();

        var manager = Manager();
        manager.SetupGet(x => x.Users).Returns(db.Users);
        manager.Setup(x => x.UpdateAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetLoginsAsync(missing))
            .ReturnsAsync([new UserLoginInfo("Ldap", "missing", "LDAP")]);
        manager.Setup(x => x.GetLoginsAsync(localAdmin)).ReturnsAsync([]);
        var service = new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker());
        var method = typeof(LdapSyncService).GetMethod("DeactivateMissingUsers", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();

        var task = (Task)method!.Invoke(service, [new HashSet<string>(["present"]), CancellationToken.None])!;
        await task;

        missing.IsActive.Should().BeFalse();
        present.IsActive.Should().BeTrue();
        unconfirmed.IsActive.Should().BeTrue();
        localAdmin.IsActive.Should().BeTrue("only directory-provisioned accounts may be disabled by the sync");
        manager.Verify(x => x.UpdateSecurityStampAsync(missing), Times.Once);

        // An empty directory result must not disable anyone.
        var survivor = new User { UserName = "survivor", EmailConfirmed = true, IsActive = true };
        db.Users.Add(survivor);
        await db.SaveChangesAsync();
        manager.Setup(x => x.GetLoginsAsync(survivor))
            .ReturnsAsync([new UserLoginInfo("Ldap", "survivor", "LDAP")]);
        await (Task)method.Invoke(service, [new HashSet<string>(), CancellationToken.None])!;
        survivor.IsActive.Should().BeTrue();

        manager.Verify(x => x.UpdateAsync(missing), Times.Once);
        manager.Verify(x => x.UpdateAsync(It.Is<User>(u => u.UserName != "missing")), Times.Never);
    }

    [Fact]
    public async Task Provision_honors_cancellation_before_reading_or_mutating_users()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var manager = Manager();

        var act = () => new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker())
            .ProvisionUserAsync(new LdapUserProfile("directory-user", "directory@example.test", null, null, null, true, "CN=user"), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        manager.Verify(x => x.FindByNameAsync(It.IsAny<string>()), Times.Never);
        manager.Verify(x => x.CreateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Authenticate_disabled_or_blank_credentials_fail_closed()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var runtime = new ExternalIdentityProviderRuntime(
            new ConfigurationBuilder().AddInMemoryCollection().Build(), db);
        var manager = Manager();
        var service = new LdapSyncService(runtime, manager.Object, NullLogger<LdapSyncService>.Instance, new RecordingSessionRevoker());

        (await service.AuthenticateAsync(string.Empty, "password")).Should().BeFalse();
        (await service.AuthenticateAndGetProfileAsync("user", string.Empty)).Should().BeNull();
    }

    [Fact]
    public async Task DeactivateMissingUsers_revokes_every_session_of_each_leaver()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        // The fake directory returned "present"; "leaver" was provisioned from it
        // earlier and is gone now. "local-admin" was never in the directory.
        var leaver = new User { UserName = "leaver", EmailConfirmed = true, IsActive = true };
        var present = new User { UserName = "present", EmailConfirmed = true, IsActive = true };
        var localAdmin = new User { UserName = "local-admin", EmailConfirmed = true, IsActive = true };
        db.Users.AddRange(leaver, present, localAdmin);
        await db.SaveChangesAsync();
        var manager = Manager();
        manager.SetupGet(x => x.Users).Returns(db.Users);
        manager.Setup(x => x.UpdateAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.UpdateSecurityStampAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetLoginsAsync(leaver)).ReturnsAsync([new UserLoginInfo("Ldap", "leaver", "LDAP")]);
        manager.Setup(x => x.GetLoginsAsync(localAdmin)).ReturnsAsync([]);
        var revoker = new RecordingSessionRevoker();
        var service = new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, revoker);

        await InvokeDeactivateMissingUsersAsync(service, ["present"]);

        leaver.IsActive.Should().BeFalse();
        revoker.Calls.Should().ContainSingle()
            .Which.Should().Be((leaver.Id, LdapSyncService.AuditSource, "Account no longer present in the LDAP directory."));
        manager.Verify(x => x.UpdateSecurityStampAsync(leaver), Times.Once);

        // An empty directory result disables nobody, so nothing is revoked either.
        revoker.Calls.Clear();
        await InvokeDeactivateMissingUsersAsync(service, []);
        revoker.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task DeactivateMissingUsers_keeps_going_when_one_revocation_fails()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var first = new User { UserName = "first-leaver", EmailConfirmed = true, IsActive = true };
        var second = new User { UserName = "second-leaver", EmailConfirmed = true, IsActive = true };
        db.Users.AddRange(first, second, new User { UserName = "present", EmailConfirmed = true, IsActive = true });
        await db.SaveChangesAsync();
        var manager = Manager();
        manager.SetupGet(x => x.Users).Returns(db.Users);
        manager.Setup(x => x.UpdateAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.UpdateSecurityStampAsync(It.IsAny<User>())).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetLoginsAsync(It.Is<User>(u => u.UserName!.EndsWith("leaver"))))
            .ReturnsAsync([new UserLoginInfo("Ldap", "leaver", "LDAP")]);
        var revoker = new RecordingSessionRevoker { FailFor = first.Id };
        var service = new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, revoker);

        await InvokeDeactivateMissingUsersAsync(service, ["present"]);

        first.IsActive.Should().BeFalse();
        second.IsActive.Should().BeFalse();
        revoker.Calls.Select(call => call.UserId).Should().BeEquivalentTo([first.Id, second.Id]);
    }

    [Fact]
    public async Task Provision_revokes_sessions_when_the_directory_disables_an_active_account()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var existing = new User { UserName = "directory-user", Email = "user@example.test", IsActive = true };
        var manager = Manager();
        manager.Setup(x => x.FindByNameAsync("directory-user")).ReturnsAsync(existing);
        manager.Setup(x => x.UpdateAsync(existing)).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.UpdateSecurityStampAsync(existing)).ReturnsAsync(IdentityResult.Success);
        manager.Setup(x => x.GetLoginsAsync(existing)).ReturnsAsync([new UserLoginInfo("Ldap", "directory-user", "LDAP")]);
        manager.Setup(x => x.GetRolesAsync(existing)).ReturnsAsync([]);
        var revoker = new RecordingSessionRevoker();
        var service = new LdapSyncService(Runtime(db), manager.Object, NullLogger<LdapSyncService>.Instance, revoker);

        // userAccountControl ACCOUNTDISABLE: the profile arrives with IsActive = false.
        await service.ProvisionUserAsync(new LdapUserProfile(
            "directory-user", "user@example.test", "Directory", "User", [], false, "CN=directory-user"));

        existing.IsActive.Should().BeFalse();
        manager.Verify(x => x.UpdateSecurityStampAsync(existing), Times.Once);
        revoker.Calls.Should().ContainSingle()
            .Which.Should().Be((existing.Id, LdapSyncService.AuditSource, "Account disabled in the LDAP directory."));

        // Already disabled (or a new, disabled account): no second revocation.
        revoker.Calls.Clear();
        await service.ProvisionUserAsync(new LdapUserProfile(
            "directory-user", "user@example.test", "Directory", "User", [], false, "CN=directory-user"));
        revoker.Calls.Should().BeEmpty();
    }

    private static async Task InvokeDeactivateMissingUsersAsync(LdapSyncService service, string[] synced)
    {
        var method = typeof(LdapSyncService).GetMethod("DeactivateMissingUsers", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();
        await (Task)method!.Invoke(service, [new HashSet<string>(synced), CancellationToken.None])!;
    }

    /// <summary>Stands in for the API-layer revoker (tokens, OpenIddict, audit).</summary>
    private sealed class RecordingSessionRevoker : IUserSessionRevoker
    {
        public List<(Guid UserId, string Source, string Reason)> Calls { get; } = [];
        public Guid? FailFor { get; init; }

        public Task RevokeAllAsync(Guid userId, string source, string reason, CancellationToken ct)
        {
            Calls.Add((userId, source, reason));
            return userId == FailFor
                ? Task.FromException(new InvalidOperationException("token store unavailable"))
                : Task.CompletedTask;
        }
    }

    private static Mock<UserManager<User>> Manager() => new(
        new Mock<IUserStore<User>>().Object, null!, null!, null!, null!, null!, null!, null!, null!);

    private static ExternalIdentityProviderRuntime Runtime(IdentityDbContext db) =>
        new(new ConfigurationBuilder().AddInMemoryCollection().Build(), db);
}
