using System.Text.RegularExpressions;

namespace His.Hope.IdentityService.Application.DbAccess;

/// <summary>
/// Database access for people (openship docs/security/db-access-design.md). Settings under
/// <see cref="SectionName"/>; the gateway URL is the in-cluster db-access-gateway Service.
/// </summary>
public sealed class DbAccessOptions
{
    public const string SectionName = "DbAccess";

    public bool Enabled { get; set; } = true;

    /// <summary>Base URL of db-access-gateway (the admin-app SQL console goes through IdentityService to it).</summary>
    public string GatewayUrl { get; set; } = "http://db-access-gateway.openship-access.svc.cluster.local:8080";

    /// <summary>Default approver group (design 15.5).</summary>
    public string ApproverGroupKey { get; set; } = DbAccessPolicy.DefaultApproverGroup;

    /// <summary>Members may give themselves <c>read</c> on public/internal databases (section 4).</summary>
    public string ReaderGroupKey { get; set; } = DbAccessPolicy.ReaderGroup;

    /// <summary>A request nobody decided within this window can no longer be approved.</summary>
    public int PendingTtlMinutes { get; set; } = 60;

    /// <summary>Lifetime of a session token (contract: at most 15 minutes, never past the grant).</summary>
    public int SessionTokenMinutes { get; set; } = 15;

    /// <summary>Audience of the session token (contract: <c>db-access</c>).</summary>
    public string TokenAudience { get; set; } = "db-access";

    /// <summary>Feature flag for CSV export (section 6); off hides the export option and refuses export grants.</summary>
    public bool ExportEnabled { get; set; }

    public int GatewayTimeoutSeconds { get; set; } = 45;
}

/// <summary>What the section 4 matrix demands for one (data class, level) request.</summary>
public sealed record DbAccessRequirement(
    bool Allowed,
    int RequiredApprovals,
    int MaxMinutes,
    bool RequiresTicket,
    bool RequiresPasskey,
    bool BreakGlass,
    bool NotifyDiscord,
    string? DeniedReason = null)
{
    public bool SelfService => Allowed && RequiredApprovals == 0;
}

/// <summary>
/// Section 4 of the design, as a pure function. General rules: the requester never approves
/// (four-eyes), approvers need MFA within 15 minutes (a passkey on <c>secret</c>), one grant
/// binds one database, at most one open grant per (person, database), no silent renewal,
/// at most 4 hours.
/// </summary>
public static class DbAccessPolicy
{
    public const string DefaultApproverGroup = "openship-db-approvers";
    public const string ReaderGroup = "openship-db-readers";
    public const string ApproverGroupPrefix = "openship-db-approvers-";
    public const int MaxGrantMinutes = 240;
    public const int MinGrantMinutes = 5;
    public const int FreshMfaMinutes = 15;

    public const string LevelRead = "read";
    public const string LevelReadUnmasked = "read-unmasked";
    public const string LevelWrite = "write";
    public const string LevelDdl = "ddl";
    public static readonly IReadOnlyList<string> Levels = [LevelRead, LevelReadUnmasked, LevelWrite, LevelDdl];

    public const string ClassPublic = "public";
    public const string ClassInternal = "internal";
    public const string ClassSensitive = "sensitive";
    public const string ClassSecret = "secret";
    public static readonly IReadOnlyList<string> DataClasses = [ClassPublic, ClassInternal, ClassSensitive, ClassSecret];

    public static readonly IReadOnlyList<string> Masks = ["full", "partial", "hash", "null"];
    public static readonly IReadOnlyList<string> ColumnLabels = [ClassSensitive, ClassSecret];

    private static readonly Regex DbName = new("^[a-z_][a-z0-9_]{0,62}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_$]{0,62}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex GroupKey = new("^openship-db-approvers(-[a-z0-9_-]{1,64})?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Ticket = new(@"^[A-Za-z0-9][A-Za-z0-9._#/:-]{1,63}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TenantKeyPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Longest cross-tenant grant on a tenant-RLS database (break-glass, section 20).</summary>
    public const int CrossTenantMaxMinutes = 60;

    /// <summary>Postgres database name as the gateway accepts it (also the Vault role prefix).</summary>
    public static bool IsValidDbName(string? value) => value is not null && DbName.IsMatch(value);

    /// <summary>Unquoted Postgres identifier (schema, table, column).</summary>
    public static bool IsValidIdentifier(string? value) => value is not null && Identifier.IsMatch(value);

    public static bool IsValidApproverGroup(string? value) => value is not null && GroupKey.IsMatch(value);

    public static bool IsValidTicket(string? value) => value is not null && Ticket.IsMatch(value);

    public static bool IsReadLevel(string level) => level is LevelRead or LevelReadUnmasked;

    /// <summary>
    /// Tenant key as the session token's <c>tenant_key</c> claim carries it (same pattern the gateway checks).
    /// </summary>
    public static bool IsValidTenantKey(string? value) => value is not null && TenantKeyPattern.IsMatch(value);

    /// <summary>
    /// Section 20: on a database flagged tenant-RLS, a grant without a tenant reads every tenant's rows, so it
    /// is break-glass with four eyes whatever the matrix says: at least two approvers, a ticket, at most
    /// <see cref="CrossTenantMaxMinutes"/> minutes, never self-service. A tenant-scoped grant, or any grant on
    /// a database without tenant RLS, keeps the section 4 requirement.
    /// </summary>
    public static DbAccessRequirement ForTenantScope(DbAccessRequirement requirement, bool tenantRls, bool hasTenantKey)
    {
        if (!requirement.Allowed || !tenantRls || hasTenantKey)
            return requirement;
        return requirement with
        {
            RequiredApprovals = Math.Max(2, requirement.RequiredApprovals),
            MaxMinutes = Math.Min(requirement.MaxMinutes, CrossTenantMaxMinutes),
            RequiresTicket = true,
            BreakGlass = true,
            NotifyDiscord = true,
        };
    }

    /// <summary>
    /// Checks of a requested tenant that need no database: the key format, that the database has tenant
    /// RLS (a tenant on any other database would only look like isolation) and that the level is not
    /// <c>ddl</c> (ddl runs as the table owner, which can turn RLS off). Null when acceptable.
    /// </summary>
    public static string? ValidateTenantKey(string? tenantKey, string? level, bool tenantRls)
    {
        if (tenantKey is null)
            return null;
        if (!IsValidTenantKey(tenantKey))
            return "Use a tenant key of 1-128 letters, digits or . _ : -";
        if (!tenantRls)
            return "This database does not isolate tenants with RLS; request it without a tenant.";
        if (level == LevelDdl)
            return "A ddl grant cannot be limited to a tenant; request ddl without a tenant (break-glass).";
        return null;
    }

    /// <param name="isReader">Requester is in <see cref="ReaderGroup"/>.</param>
    public static DbAccessRequirement Evaluate(string dataClass, string level, bool isReader)
    {
        if (!DataClasses.Contains(dataClass))
            return Denied("unknown data class");
        if (!Levels.Contains(level))
            return Denied("unknown level");

        // ddl is break-glass on every class: two approvers; secret also notifies Discord.
        if (level == LevelDdl)
            return new(true, 2, 60, RequiresTicket: dataClass == ClassSecret, RequiresPasskey: dataClass == ClassSecret,
                BreakGlass: true, NotifyDiscord: dataClass == ClassSecret);

        return dataClass switch
        {
            ClassPublic or ClassInternal => level switch
            {
                // Self-service for openship-db-readers; anyone else needs one approver.
                LevelRead => new(true, isReader ? 0 : 1, MaxGrantMinutes, false, false, false, false),
                LevelReadUnmasked => new(true, 1, MaxGrantMinutes, false, false, false, false),
                _ => new(true, 1, MaxGrantMinutes, false, false, false, false), // write: 1 approver, MFA <= 15 min
            },
            ClassSensitive => level switch
            {
                LevelRead => new(true, 1, 120, false, false, false, false),
                LevelReadUnmasked => new(true, 2, 120, false, false, false, false),
                _ => new(true, 2, 60, false, false, false, false),
            },
            // secret: passkey for requester and approvers; decision 15.3: read-unmasked only as break-glass.
            _ => level switch
            {
                LevelRead => new(true, 2, 60, false, true, false, false),
                LevelReadUnmasked => new(true, 2, 30, true, true, BreakGlass: true, NotifyDiscord: true),
                _ => new(true, 2, 30, true, true, false, false),
            },
        };
    }

    private static DbAccessRequirement Denied(string reason) => new(false, 0, 0, false, false, false, false, reason);

    /// <summary>Request validation independent of the database row.</summary>
    public static Dictionary<string, string[]> ValidateRequest(
        string? level, int durationMinutes, string? reason, string? ticket, bool export, DbAccessRequirement? requirement, bool exportEnabled)
    {
        var errors = new Dictionary<string, string[]>();
        if (level is null || !Levels.Contains(level))
            errors["level"] = ["Choose read, read-unmasked, write or ddl."];
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length < 10 || trimmedReason.Length > 500)
            errors["reason"] = ["Give a reason of 10-500 characters."];
        if (requirement is { Allowed: true })
        {
            if (durationMinutes < MinGrantMinutes || durationMinutes > requirement.MaxMinutes)
                errors["durationMinutes"] = [$"Duration must be {MinGrantMinutes}-{requirement.MaxMinutes} minutes for this database and level."];
            if (requirement.RequiresTicket && !IsValidTicket(ticket?.Trim()))
                errors["ticketRef"] = ["This database and level need a ticket number."];
        }
        if (ticket is { Length: > 0 } && !IsValidTicket(ticket.Trim()))
            errors["ticketRef"] = ["Ticket numbers use 2-64 letters, digits or . _ # / : -"];
        if (export && !exportEnabled)
            errors["export"] = ["Export is not enabled."];
        if (export && level is LevelDdl)
            errors["export"] = ["Export is not available on ddl grants."];
        return errors;
    }

    /// <summary>Status as the gateway contract names it (section 16): active | revoked | expired.</summary>
    public static string ContractStatus(string status, DateTime? expiresAt, DateTime nowUtc) => status switch
    {
        "active" when expiresAt is { } end && end > nowUtc => "active",
        "active" or "expired" => "expired",
        _ => "revoked",
    };
}
