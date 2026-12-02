using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;

namespace His.Hope.IdentityService.Api.Configuration;

/// <summary>
/// IdentityService is the issuer its bearer scheme validates, so the scheme reads the issuer and
/// signing keys from this process's OpenIddict server options instead of downloading its own
/// discovery document and JWKS over HTTP. The keys are the ones the JWKS endpoint publishes
/// (loaded once at startup), so validation is unchanged.
/// </summary>
/// <remarks>
/// Needed since OpenIddict 6 moved Microsoft.IdentityModel.Protocols to 8.x: its
/// ConfigurationManager retries a metadata download that never succeeded on every request,
/// so an unreachable self-address cost a connect timeout per authenticated API call.
/// </remarks>
public sealed class LocalIssuerJwtBearerConfiguration(IOptionsMonitor<OpenIddictServerOptions> serverOptions)
    : IPostConfigureOptions<JwtBearerOptions>
{
    public void PostConfigure(string? name, JwtBearerOptions options)
    {
        if (!string.Equals(name, JwtBearerDefaults.AuthenticationScheme, StringComparison.Ordinal))
            return;

        var server = serverOptions.CurrentValue;
        if (server.Issuer is null)
            return;

        var configuration = new OpenIdConnectConfiguration { Issuer = server.Issuer.AbsoluteUri };
        foreach (var credentials in server.SigningCredentials)
        {
            if (credentials.Key is AsymmetricSecurityKey)
                configuration.SigningKeys.Add(credentials.Key);
        }

        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
    }
}
