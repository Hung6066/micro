using System.Net;
using FluentAssertions;
using His.Hope.IdentityService.Application.KnownDevices;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.Tests;

public sealed class KnownDeviceHelpersTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
        "Chrome", "Windows", "desktop")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0",
        "Edge", "Windows", "desktop")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Safari/605.1.15",
        "Safari", "macOS", "desktop")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1",
        "Safari", "iOS", "mobile")]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/131.0 Mobile/15E148 Safari/604.1",
        "Chrome", "iOS", "tablet")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",
        "Chrome", "Android", "mobile")]
    [InlineData("Mozilla/5.0 (Linux; Android 13; SM-X700) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/23.0 Chrome/115.0.0.0 Safari/537.36",
        "Samsung Internet", "Android", "tablet")]
    [InlineData("Mozilla/5.0 (X11; Ubuntu; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0",
        "Firefox", "Linux", "desktop")]
    [InlineData("", "Unknown", "Unknown", "unknown")]
    [InlineData(null, "Unknown", "Unknown", "unknown")]
    public void User_agent_is_reduced_to_browser_os_and_device_type(string? userAgent, string browser, string os, string deviceType)
    {
        var info = UserAgentParser.Parse(userAgent);

        info.Should().Be(new UserAgentInfo(browser, os, deviceType));
    }

    [Fact]
    public void Default_device_name_is_vietnamese_unless_the_user_prefers_english()
    {
        var info = new UserAgentInfo("Chrome", "Windows", "desktop");

        UserAgentParser.DefaultName(info).Should().Be("Chrome trên Windows");
        UserAgentParser.DefaultName(info, "vi-VN").Should().Be("Chrome trên Windows");
        UserAgentParser.DefaultName(info, "en-US").Should().Be("Chrome on Windows");
        UserAgentParser.DefaultName(new UserAgentInfo("Unknown", "Unknown", "unknown")).Should().Be("Thiết bị không xác định");
    }

    [Theory]
    [InlineData("203.0.113.77", "203.0.113.0/24")]
    [InlineData("10.1.2.3", "10.1.2.0/24")]
    [InlineData("::ffff:198.51.100.9", "198.51.100.0/24")]
    [InlineData("2001:db8:1234:5678:9abc::1", "2001:db8:1234::/48")]
    [InlineData("::1", "::/48")]
    public void Ip_address_is_masked_to_its_network(string address, string expected)
    {
        IpAddressMasker.Mask(IPAddress.Parse(address)).Should().Be(expected);
    }

    [Fact]
    public void Missing_or_invalid_ip_address_has_no_mask()
    {
        IpAddressMasker.Mask((IPAddress?)null).Should().BeNull();
        IpAddressMasker.Mask("not-an-ip").Should().BeNull();
    }

    [Fact]
    public void Number_choices_are_three_distinct_two_digit_numbers_including_the_correct_one()
    {
        for (var i = 0; i < 500; i++)
        {
            var generated = SignInNumberMatch.Generate();

            generated.Choices.Should().HaveCount(3);
            generated.Choices.Should().OnlyHaveUniqueItems();
            generated.Choices.Should().Contain(generated.CorrectNumber);
            generated.Choices.Should().OnlyContain(number => number >= 10 && number <= 99);
        }
    }

    [Fact]
    public void Correct_number_is_not_always_in_the_same_position()
    {
        var positions = Enumerable.Range(0, 300)
            .Select(_ => SignInNumberMatch.Generate())
            .Select(generated => generated.Choices.ToList().IndexOf(generated.CorrectNumber))
            .Distinct()
            .ToList();

        positions.Should().HaveCount(3);
    }

    [Fact]
    public void Cloudflare_location_is_used_only_through_a_trusted_proxy()
    {
        var resolver = new CloudflareApproximateLocationResolver();

        resolver.Resolve(new ApproximateLocationLookup(null, ViaTrustedProxy: true, "vn", "Ho Chi Minh", "Thu Duc"))
            .Should().Be("Thu Duc, Ho Chi Minh, VN");
        resolver.Resolve(new ApproximateLocationLookup(null, ViaTrustedProxy: false, "VN", "Ho Chi Minh", "Thu Duc"))
            .Should().BeNull();
        resolver.Resolve(new ApproximateLocationLookup(null, ViaTrustedProxy: true, "XX", null, null))
            .Should().BeNull();
        resolver.Resolve(new ApproximateLocationLookup(null, ViaTrustedProxy: true, "VN", "<script>", null))
            .Should().Be("script, VN");
    }

    [Theory]
    [InlineData(null, UnfamiliarDeviceMode.Warn)]
    [InlineData("off", UnfamiliarDeviceMode.Off)]
    [InlineData("Enforce", UnfamiliarDeviceMode.Enforce)]
    [InlineData("bogus", UnfamiliarDeviceMode.Warn)]
    public void Unfamiliar_device_mode_defaults_to_warn(string? configured, UnfamiliarDeviceMode expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [UnfamiliarDevicePolicy.ModeKey] = configured })
            .Build();

        UnfamiliarDevicePolicy.ResolveMode(configuration).Should().Be(expected);
    }

    [Fact]
    public void Device_token_hash_is_lowercase_sha256_hex()
    {
        var hash = UnfamiliarDevicePolicy.HashToken("token");

        hash.Should().HaveLength(64).And.MatchRegex("^[0-9a-f]{64}$");
        UnfamiliarDevicePolicy.HashToken("token").Should().Be(hash);
    }
}
