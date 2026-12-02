using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace His.Hope.AspNetCore.Authentication.Revocation;

public static class TokenRevocationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared access-token revocation check bound to <c>Authentication:Revocation</c>.
    /// Called by both shared JWT registrations; idempotent. The check needs an
    /// <see cref="ITokenRevocationStore"/> (Redis: <c>AddHisHopeTokenRevocationStore</c> in
    /// <c>His.Hope.Infrastructure</c>, registered by the service platform).
    /// </summary>
    public static IServiceCollection AddHisHopeTokenRevocationCheck(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(TokenRevocationValidator)))
            return services;

        services.AddOptions<TokenRevocationOptions>()
            .Bind(configuration.GetSection(TokenRevocationOptions.SectionName));
        services.TryAddSingleton<TokenRevocationValidator>(provider => new TokenRevocationValidator(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<TokenRevocationOptions>>(),
            provider,
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TokenRevocationValidator>>()));
        return services;
    }
}
