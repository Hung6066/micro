using FluentAssertions;
using His.Hope.IdentityService.Domain.Entities;

namespace His.Hope.IdentityService.Domain.Tests;

public class KnownDeviceTests
{
    [Fact]
    public void Device_is_trusted_only_while_trusted_and_not_revoked()
    {
        var device = new KnownDevice();
        device.IsTrusted.Should().BeFalse("a device that was only seen is not trusted");

        device.TrustedAt = DateTime.UtcNow;
        device.IsTrusted.Should().BeTrue();

        device.RevokedAt = DateTime.UtcNow;
        device.IsTrusted.Should().BeFalse("a forgotten or reported device is never trusted");
    }

    [Fact]
    public void New_user_does_not_require_a_password_change()
    {
        new User().PasswordChangeRequired.Should().BeFalse();
    }
}
