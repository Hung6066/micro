using System.Net;
using His.Hope.IdentityService.Api.Composition;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

public sealed class PodAddressHostFilteringTests
{
    [Fact]
    public void Pod_addresses_are_added_in_host_header_form_and_public_hosts_are_kept()
    {
        var allowed = PodAddressHostFiltering.WithAddresses(new[] { "identity-api.nacoms.com.vn", "micro-identityservice" },
        [
            IPAddress.Parse("10.42.3.17"),
            IPAddress.Parse("fe80::1%2"),
            IPAddress.Loopback,
            IPAddress.Parse("10.42.3.17")
        ]);

        Assert.Equal(
            new[] { "identity-api.nacoms.com.vn", "micro-identityservice", "10.42.3.17", "[fe80::1]" },
            allowed);
    }

    [Fact]
    public void An_empty_or_wildcard_list_is_left_alone()
    {
        Assert.Equal(new[] { "*" }, PodAddressHostFiltering.WithAddresses(new[] { "*" }, [IPAddress.Parse("10.42.3.17")]));
        Assert.Empty(PodAddressHostFiltering.WithAddresses(Array.Empty<string>(), [IPAddress.Parse("10.42.3.17")]));
    }

    [Fact]
    public void Configured_hosts_are_extended_only_when_enabled()
    {
        static IList<string> Resolve(bool enabled)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "identity-api.nacoms.com.vn",
                [PodAddressHostFiltering.ConfigKey] = enabled ? "true" : "false"
            });
            builder.AddPodAddressHostFiltering();
            using var app = builder.Build();
            return app.Services.GetRequiredService<IOptions<HostFilteringOptions>>().Value.AllowedHosts;
        }

        Assert.Equal(new[] { "identity-api.nacoms.com.vn" }, Resolve(enabled: false));
        var enabledHosts = Resolve(enabled: true);
        Assert.Equal("identity-api.nacoms.com.vn", enabledHosts[0]);
        Assert.DoesNotContain("127.0.0.1", enabledHosts);
    }
}
