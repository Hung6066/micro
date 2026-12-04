using His.Hope.Secrets;
using His.Hope.ServiceDefaults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.ServiceDefaults.Tests;

/// <summary>SMTP provider (e.g. Gmail with an app password kept in Vault): configuration checks.</summary>
public sealed class SmtpEmailSenderTests
{
    [Theory]
    [InlineData("", "no-reply@nacoms.vn", "noreply@gmail.com")]
    [InlineData("smtp.gmail.com", "", "noreply@gmail.com")]
    [InlineData("smtp.gmail.com", "no-reply@nacoms.vn", "")]
    public async Task Missing_smtp_settings_are_reported_as_not_configured(string host, string from, string username)
    {
        using var provider = Build(host, from, username, password: "app-password");

        await Assert.ThrowsAsync<ExternalProviderNotConfiguredException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
    }

    [Fact]
    public async Task The_password_must_come_from_vault()
    {
        using var provider = Build("smtp.gmail.com", "no-reply@nacoms.vn", "noreply@gmail.com", password: null);

        var error = await Assert.ThrowsAsync<ExternalProviderNotConfiguredException>(() =>
            provider.GetRequiredService<IExternalEmailSender>().SendAsync("user@example.test", "s", "b"));
        Assert.Contains("Vault", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(string host, string from, string username, string? password)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalProviders:Email:Enabled"] = "true",
            ["ExternalProviders:Email:Provider"] = "smtp",
            ["ExternalProviders:Email:SmtpHost"] = host,
            ["ExternalProviders:Email:SmtpUsername"] = username,
            ["ExternalProviders:Email:From"] = from,
            ["ExternalProviders:Email:ApiKeySecretPath"] = "email/smtp",
            ["ExternalProviders:Email:ApiKeySecretKey"] = "password",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHisHopeExternalProviderBindings(configuration);
        services.AddSingleton<IVaultSecretProvider>(new Secret(password));
        return services.BuildServiceProvider();
    }

    private sealed class Secret(string? password) : IVaultSecretProvider
    {
        public Task<string?> GetAsync(string path, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(path == "email/smtp" && key == "password" ? password : null);

        public Task PutAsync(string path, string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
