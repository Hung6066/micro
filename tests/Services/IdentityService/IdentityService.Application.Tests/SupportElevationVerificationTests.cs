using FluentAssertions;
using His.Hope.IdentityService.Application.Security;
using Xunit;

namespace IdentityService.Application.Tests;

public sealed class SupportElevationVerificationTests
{
    private static readonly Guid Operator = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);

    private static bool Check(
        string status = "approved",
        Guid? elevationOperator = null,
        DateTime? expires = null,
        string elevationSource = "hq",
        string elevationTarget = "manufacturing",
        string permissionsJson = "[\"commerce.orders.update\"]",
        Guid? caller = null,
        string source = "hq",
        string target = "manufacturing",
        string[]? permissions = null) =>
        SupportElevationVerification.Approves(status, elevationOperator ?? Operator, expires ?? Now.AddHours(1), elevationSource,
            elevationTarget, permissionsJson, "approved", caller ?? Operator, source, target,
            permissions ?? ["commerce.orders.update"], Now);

    [Fact]
    public void An_approved_live_elevation_for_this_operator_tenants_and_permission_approves() =>
        Check().Should().BeTrue();

    [Fact]
    public void Tenant_names_compare_without_case() =>
        Check(source: "HQ", target: "Manufacturing").Should().BeTrue();

    [Theory]
    [InlineData("pending")]
    [InlineData("rejected")]
    [InlineData("revoked")]
    public void An_elevation_that_is_not_approved_is_refused(string status) =>
        Check(status: status).Should().BeFalse();

    [Fact]
    public void An_expired_elevation_is_refused() =>
        Check(expires: Now).Should().BeFalse();

    [Fact]
    public void Another_operators_elevation_is_refused() =>
        Check(caller: Guid.NewGuid()).Should().BeFalse();

    [Fact]
    public void A_missing_operator_id_is_refused() =>
        Check(caller: Guid.Empty, elevationOperator: Guid.Empty).Should().BeFalse();

    [Fact]
    public void Another_target_or_source_tenant_is_refused()
    {
        Check(target: "other").Should().BeFalse();
        Check(source: "other").Should().BeFalse();
    }

    [Fact]
    public void Every_requested_permission_must_be_granted()
    {
        Check(permissions: ["commerce.orders.update", "commerce.customers.manage"]).Should().BeFalse();
        Check(permissions: []).Should().BeFalse();
        Check(permissionsJson: "not json").Should().BeFalse();
    }
}
