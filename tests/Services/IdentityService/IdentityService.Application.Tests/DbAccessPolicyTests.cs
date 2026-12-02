using His.Hope.IdentityService.Application.DbAccess;
using Xunit;

namespace His.Hope.IdentityService.Application.Tests;

/// <summary>Section 4 of openship docs/security/db-access-design.md, row by row.</summary>
public sealed class DbAccessPolicyTests
{
    [Theory]
    // class, level, reader, approvals, max minutes, ticket, passkey, break-glass
    [InlineData("public", "read", true, 0, 240, false, false, false)]
    [InlineData("internal", "read", true, 0, 240, false, false, false)]
    [InlineData("internal", "read", false, 1, 240, false, false, false)]
    [InlineData("internal", "read-unmasked", true, 1, 240, false, false, false)]
    [InlineData("internal", "write", true, 1, 240, false, false, false)]
    [InlineData("internal", "ddl", true, 2, 60, false, false, true)]
    [InlineData("sensitive", "read", true, 1, 120, false, false, false)]
    [InlineData("sensitive", "read-unmasked", false, 2, 120, false, false, false)]
    [InlineData("sensitive", "write", false, 2, 60, false, false, false)]
    [InlineData("sensitive", "ddl", false, 2, 60, false, false, true)]
    [InlineData("secret", "read", true, 2, 60, false, true, false)]
    [InlineData("secret", "read-unmasked", true, 2, 30, true, true, true)]
    [InlineData("secret", "write", false, 2, 30, true, true, false)]
    [InlineData("secret", "ddl", false, 2, 60, true, true, true)]
    public void Matrix_matches_the_design(
        string dataClass, string level, bool reader, int approvals, int maxMinutes, bool ticket, bool passkey, bool breakGlass)
    {
        var requirement = DbAccessPolicy.Evaluate(dataClass, level, reader);

        Assert.True(requirement.Allowed);
        Assert.Equal(approvals, requirement.RequiredApprovals);
        Assert.Equal(maxMinutes, requirement.MaxMinutes);
        Assert.Equal(ticket, requirement.RequiresTicket);
        Assert.Equal(passkey, requirement.RequiresPasskey);
        Assert.Equal(breakGlass, requirement.BreakGlass);
        Assert.True(requirement.MaxMinutes <= DbAccessPolicy.MaxGrantMinutes);
    }

    [Fact]
    public void Secret_break_glass_notifies_discord_and_self_service_is_only_reader_read_on_low_classes()
    {
        Assert.True(DbAccessPolicy.Evaluate("secret", "ddl", true).NotifyDiscord);
        Assert.True(DbAccessPolicy.Evaluate("secret", "read-unmasked", true).NotifyDiscord);
        Assert.False(DbAccessPolicy.Evaluate("sensitive", "ddl", true).NotifyDiscord);

        foreach (var dataClass in DbAccessPolicy.DataClasses)
            foreach (var level in DbAccessPolicy.Levels)
            {
                var selfService = DbAccessPolicy.Evaluate(dataClass, level, isReader: true).SelfService;
                Assert.Equal(level == "read" && dataClass is "public" or "internal" && level == "read", selfService);
                Assert.False(DbAccessPolicy.Evaluate(dataClass, level, isReader: false).SelfService);
            }
    }

    [Theory]
    [InlineData("top-secret", "read")]
    [InlineData("internal", "admin")]
    public void Unknown_class_or_level_is_refused(string dataClass, string level) =>
        Assert.False(DbAccessPolicy.Evaluate(dataClass, level, true).Allowed);

    [Fact]
    public void Request_validation_enforces_duration_reason_ticket_and_export_flag()
    {
        var secretWrite = DbAccessPolicy.Evaluate("secret", "write", false);
        var errors = DbAccessPolicy.ValidateRequest("write", 31, "short", null, export: true, secretWrite, exportEnabled: false);
        Assert.Contains("durationMinutes", errors.Keys);
        Assert.Contains("reason", errors.Keys);
        Assert.Contains("ticketRef", errors.Keys);
        Assert.Contains("export", errors.Keys);

        Assert.Empty(DbAccessPolicy.ValidateRequest("write", 30, "Fix one broken order row", "INC-2041", false, secretWrite, false));
        Assert.Contains("level", DbAccessPolicy.ValidateRequest("owner", 30, "Fix one broken order row", null, false, null, false).Keys);
        Assert.Contains("export", DbAccessPolicy.ValidateRequest("ddl", 30, "Emergency index rebuild", "INC-1", true,
            DbAccessPolicy.Evaluate("internal", "ddl", false), exportEnabled: true).Keys);
    }

    [Theory]
    [InlineData("active", 5, "active")]
    [InlineData("active", -1, "expired")]
    [InlineData("expired", -1, "expired")]
    [InlineData("revoked", 5, "revoked")]
    [InlineData("pending", 5, "revoked")]
    [InlineData("rejected", 5, "revoked")]
    public void Contract_status_is_active_revoked_or_expired(string status, int minutesLeft, string expected)
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, DbAccessPolicy.ContractStatus(status, now.AddMinutes(minutesLeft), now));
    }

    [Theory]
    [InlineData("osdb_deb8aec8c19423482fff1572ce539bd2", true)]
    [InlineData("openship", true)]
    [InlineData("Osdb", false)]
    [InlineData("osdb-1", false)]
    [InlineData("", false)]
    public void Database_names_match_the_gateway(string name, bool valid) =>
        Assert.Equal(valid, DbAccessPolicy.IsValidDbName(name));

    [Theory]
    [InlineData("openship-db-approvers", true)]
    [InlineData("openship-db-approvers-osdb_deb8", true)]
    [InlineData("openship-console-viewer", false)]
    public void Approver_groups_use_the_documented_names(string key, bool valid) =>
        Assert.Equal(valid, DbAccessPolicy.IsValidApproverGroup(key));

    // Section 20: tenant-scoped grants.

    [Theory]
    [InlineData("public", "read", true)]
    [InlineData("internal", "read", true)]
    [InlineData("internal", "write", false)]
    [InlineData("sensitive", "read", false)]
    [InlineData("secret", "read-unmasked", false)]
    [InlineData("secret", "ddl", false)]
    public void Cross_tenant_grant_on_a_tenant_rls_database_is_break_glass_with_four_eyes(string dataClass, string level, bool reader)
    {
        var matrix = DbAccessPolicy.Evaluate(dataClass, level, reader);
        var cross = DbAccessPolicy.ForTenantScope(matrix, tenantRls: true, hasTenantKey: false);

        Assert.True(cross.Allowed);
        Assert.False(cross.SelfService);
        Assert.Equal(Math.Max(2, matrix.RequiredApprovals), cross.RequiredApprovals);
        Assert.True(cross.RequiredApprovals >= 2);
        Assert.True(cross.BreakGlass);
        Assert.True(cross.NotifyDiscord);
        Assert.True(cross.RequiresTicket);
        Assert.Equal(matrix.RequiresPasskey, cross.RequiresPasskey);
        Assert.Equal(Math.Min(matrix.MaxMinutes, DbAccessPolicy.CrossTenantMaxMinutes), cross.MaxMinutes);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Tenant_scoped_grants_and_databases_without_tenant_rls_keep_the_matrix(bool tenantRls, bool hasTenantKey)
    {
        var matrix = DbAccessPolicy.Evaluate("internal", "read", isReader: true);
        Assert.Equal(matrix, DbAccessPolicy.ForTenantScope(matrix, tenantRls, hasTenantKey));
    }

    [Fact]
    public void A_denied_level_stays_denied_on_a_tenant_rls_database()
    {
        var denied = DbAccessPolicy.Evaluate("unknown", "read", isReader: false);
        Assert.Equal(denied, DbAccessPolicy.ForTenantScope(denied, tenantRls: true, hasTenantKey: false));
    }

    [Theory]
    [InlineData(null, "read", false, null)]
    [InlineData("manufacturing", "read", true, null)]
    [InlineData("nacoms-group.hn:01", "write", true, null)]
    [InlineData("manufacturing", "read", false, "does not isolate tenants")]
    [InlineData("manufacturing", "ddl", true, "ddl grant cannot be limited")]
    [InlineData("bad key", "read", true, "Use a tenant key")]
    [InlineData("x'; --", "read", true, "Use a tenant key")]
    public void Tenant_key_validation(string? tenantKey, string level, bool tenantRls, string? error)
    {
        var result = DbAccessPolicy.ValidateTenantKey(tenantKey, level, tenantRls);
        if (error is null)
            Assert.Null(result);
        else
            Assert.Contains(error, result);
    }
}
