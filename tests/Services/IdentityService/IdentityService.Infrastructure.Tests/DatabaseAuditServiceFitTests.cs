using His.Hope.IdentityService.Infrastructure.Services;
using Xunit;

namespace His.Hope.IdentityService.Infrastructure.Tests;

public sealed class DatabaseAuditServiceFitTests
{
    [Fact]
    public void Values_within_the_column_length_are_kept()
    {
        Assert.Null(DatabaseAuditService.Fit(null, 100));
        Assert.Equal("/api/v1/auth/login", DatabaseAuditService.Fit("/api/v1/auth/login", 100));
        Assert.Equal(new string('a', 100), DatabaseAuditService.Fit(new string('a', 100), 100));
    }

    [Fact]
    public void Longer_values_are_cut_to_the_column_length_and_marked()
    {
        var path = "/Account/Mfa?returnUrl=" + new string('x', 300);
        var fitted = DatabaseAuditService.Fit(path, 100)!;
        Assert.Equal(100, fitted.Length);
        Assert.EndsWith("…", fitted);
        Assert.StartsWith("/Account/Mfa?returnUrl=", fitted);
    }
}
