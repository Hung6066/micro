namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>
/// Configuration for PostgreSQL row-level security as the second tenant barrier
/// (ADR 019). Bound from the <c>TenantRls</c> configuration section.
/// </summary>
/// <remarks>
/// Two switches are deliberately separate so a rolling deployment never locks pods out:
/// <list type="bullet">
/// <item><see cref="Enabled"/>: every EF Core connection runs
/// <c>set_config('app.tenant_key', …)</c> when it opens. Harmless while the policies are
/// not enforced.</item>
/// <item><see cref="Enforce"/>: the migration path turns <c>ENABLE</c> + <c>FORCE ROW LEVEL
/// SECURITY</c> on (or off) for every tenant-scoped table. Defaults to <see cref="Enabled"/>.
/// Roll out as Enabled=true/Enforce=false first, then Enforce=true; roll back in the reverse
/// order.</item>
/// </list>
/// </remarks>
public sealed class TenantRlsOptions
{
    public const string SectionName = "TenantRls";

    /// <summary>Set <c>app.tenant_key</c> on every connection opened by EF Core.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Enforce RLS (ENABLE + FORCE) on tenant-scoped tables when the migration path runs.
    /// <c>null</c> follows <see cref="Enabled"/>.
    /// </summary>
    public bool? Enforce { get; set; }

    /// <summary>
    /// Connection string name of a login that is a member of the <c>&lt;db&gt;_cross_tenant</c>
    /// group role. Used only by fan-out jobs to discover tenants while RLS is enforced.
    /// </summary>
    public string? CrossTenantConnectionName { get; set; }

    /// <summary>
    /// Vault database role (for example <c>osdb_x-cross-tenant</c>) whose leased login is a member
    /// of the <c>&lt;db&gt;_cross_tenant</c> group. Fan-out discovery then connects to the service's
    /// default host/database with credentials from <c>database/creds/&lt;role&gt;</c> (renewed like
    /// the service login). Requires <c>Vault:Database:Enabled=true</c>; wins over
    /// <see cref="CrossTenantConnectionName"/>.
    /// </summary>
    public string? CrossTenantVaultRole { get; set; }

    /// <summary>
    /// Group role granted the read-only <c>tenant_cross_read</c> policy. Empty means the
    /// convention <c>current_database() || '_cross_tenant'</c>.
    /// </summary>
    public string? CrossTenantRole { get; set; }

    /// <summary>
    /// Tenants that fan-out jobs process when RLS is enforced and no
    /// <see cref="CrossTenantConnectionName"/> is configured (the job cannot see other tenants'
    /// rows then). Dedicated placements bound to a connection are always added.
    /// </summary>
    public List<string> FallbackTenants { get; set; } = [];

    public bool EnforceEffective => Enforce ?? Enabled;

    /// <summary>Throws when the combination would lock the application out.</summary>
    public void Validate()
    {
        if (EnforceEffective && !Enabled)
            throw new InvalidOperationException(
                "TenantRls:Enforce=true requires TenantRls:Enabled=true; enforcing row-level security " +
                "without setting app.tenant_key on each connection returns no rows to the application.");
    }
}
