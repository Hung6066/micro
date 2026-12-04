using FluentAssertions;
using His.Hope.IdentityService.Application.Security;
using Xunit;

namespace IdentityService.Application.Tests;

public sealed class BuyerProvisioningCallerRuleTests
{
    private const string Scope = "identity.buyer-accounts.provision";
    private static readonly string[] Allowed = ["commerce-service"];

    [Fact]
    public void An_allowed_workload_with_the_scope_may_provision()
    {
        BuyerProvisioningCallerRule.IsAllowed("workload", "commerce-service", ["openid", Scope], Allowed, Scope, "workload").Should().BeTrue();
    }

    [Theory]
    [InlineData("human", "commerce-service", true)]     // a person, even through the right client
    [InlineData("workload", "other-service", true)]     // a client not on the list
    [InlineData("workload", "commerce-service", false)] // without the scope
    [InlineData("workload", null, true)]
    public void Everyone_else_is_refused(string principalType, string? clientId, bool withScope)
    {
        string[] scopes = withScope ? [Scope] : ["openid"];
        BuyerProvisioningCallerRule.IsAllowed(principalType, clientId, scopes, Allowed, Scope, "workload").Should().BeFalse();
    }

    [Fact]
    public void An_empty_allow_list_switches_the_endpoint_off()
    {
        BuyerProvisioningCallerRule.IsAllowed("workload", "commerce-service", [Scope], [], Scope, "workload").Should().BeFalse();
    }
}
