namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// One OpenShip database people can ask to access (docs/security/db-access-design.md, openship repo).
/// <see cref="DataClass"/> is the Zero Trust 2.8 label of the database and decides the approval policy.
/// </summary>
public class DbAccessDatabase
{
    public Guid Id { get; set; }
    /// <summary>Postgres database name (e.g. <c>osdb_…</c>); also the session token's <c>db</c> claim.</summary>
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Owning service, e.g. IdentityService, contentservice.</summary>
    public string? Service { get; set; }
    /// <summary>public | internal | sensitive | secret (2.8).</summary>
    public string DataClass { get; set; } = "secret";
    /// <summary>Optional approver group (<c>openship-db-approvers-&lt;db&gt;</c>); null = the default approver group.</summary>
    public string? ApproverGroupKey { get; set; }
    /// <summary>
    /// The database isolates tenants with Postgres RLS on <c>app.tenant_key</c> (micro ADR 019). A grant on it may
    /// name one tenant; a grant without one is cross-tenant and needs break-glass approval. Null means false.
    /// </summary>
    public bool? TenantRls { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime AddedAt { get; set; }
    public string AddedByEmail { get; set; } = string.Empty;
    public DateTime? ChangedAt { get; set; }
    public string? ChangedByEmail { get; set; }
}

/// <summary>A time-limited, approved access of one person to one database at one level.</summary>
public class DbAccessGrant
{
    public const string StatusPending = "pending";
    public const string StatusActive = "active";
    public const string StatusRejected = "rejected";
    public const string StatusRevoked = "revoked";
    public const string StatusExpired = "expired";
    public const string StatusCancelled = "cancelled";

    public Guid Id { get; set; }
    public Guid DatabaseId { get; set; }
    public string DbName { get; set; } = string.Empty;
    /// <summary>Label of the database when the grant was requested; the policy was evaluated on it.</summary>
    public string DataClass { get; set; } = string.Empty;
    /// <summary>read | read-unmasked | write | ddl.</summary>
    public string Level { get; set; } = string.Empty;
    /// <summary>
    /// Tenant (an active <c>iam_scopes</c> tenant key) the grant is limited to; the gateway sets
    /// <c>app.tenant_key</c> to it on every connection. Null = no tenant.
    /// </summary>
    public string? TenantKey { get; set; }
    /// <summary>
    /// Requested without a tenant on a database flagged <see cref="DbAccessDatabase.TenantRls"/>: the grant
    /// spans every tenant and was approved as break-glass.
    /// </summary>
    public bool CrossTenant { get; set; }
    public bool Export { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? TicketRef { get; set; }
    public int DurationMinutes { get; set; }
    public int RequiredApprovals { get; set; }
    public bool RequiresPasskey { get; set; }
    public bool BreakGlass { get; set; }
    public string ApproverGroupKey { get; set; } = string.Empty;
    public string Status { get; set; } = StatusPending;
    public Guid RequestedBy { get; set; }
    public string RequestedByEmail { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
    public DateTime PendingUntil { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public string? ClosedByEmail { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? CloseReason { get; set; }
}

/// <summary>One approver's decision on a grant (four-eyes: never the requester, one row per approver).</summary>
public class DbAccessApproval
{
    public const string DecisionApprove = "approve";
    public const string DecisionReject = "reject";

    public Guid Id { get; set; }
    public Guid GrantId { get; set; }
    public Guid ApproverId { get; set; }
    public string ApproverEmail { get; set; } = string.Empty;
    public string Decision { get; set; } = DecisionApprove;
    public string? Comment { get; set; }
    public bool WithPasskey { get; set; }
    public DateTime DecidedAt { get; set; }
}

/// <summary>Column masking rule (design section 8), read by db-access-gateway.</summary>
public class DbColumnClassification
{
    public Guid Id { get; set; }
    public string Db { get; set; } = string.Empty;
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    /// <summary>2.8 label of the column (sensitive | secret).</summary>
    public string Label { get; set; } = string.Empty;
    /// <summary>full | partial | hash | null.</summary>
    public string Mask { get; set; } = "full";
    public DateTime ChangedAt { get; set; }
    public string ChangedByEmail { get; set; } = string.Empty;
}

/// <summary>A proposed column classification change; applied only after another admin approves it.</summary>
public class DbColumnClassificationChange
{
    public const string ActionUpsert = "upsert";
    public const string ActionDelete = "delete";
    public const string StatusPending = "pending";
    public const string StatusApplied = "applied";
    public const string StatusRejected = "rejected";

    public Guid Id { get; set; }
    public string Action { get; set; } = ActionUpsert;
    public string Db { get; set; } = string.Empty;
    public string SchemaName { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string? Mask { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = StatusPending;
    public Guid RequestedBy { get; set; }
    public string RequestedByEmail { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecidedByEmail { get; set; }
    public DateTime? DecidedAt { get; set; }
}

/// <summary>
/// Statement audit record posted by db-access-gateway (contract section 16, plus 16.1 <c>source_reason</c>).
/// Literals are already normalized away by the gateway; nothing here holds row data.
/// </summary>
public class DbAccessAuditRecord
{
    public Guid Id { get; set; }
    public DateTime Time { get; set; }
    public DateTime ReceivedAt { get; set; }
    public Guid? GrantId { get; set; }
    public string GrantIdRaw { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Db { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    /// <summary>Tenant the session was limited to (<c>tenant_key</c>, section 20); null for an unscoped session.</summary>
    public string? TenantKey { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? SourceReason { get; set; }
    public string? StatementFingerprint { get; set; }
    public string? StatementNormalized { get; set; }
    public string StatementSha256 { get; set; } = string.Empty;
    public long RowsReturned { get; set; }
    public long RowsAffected { get; set; }
    public long DurationMs { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? BlockReason { get; set; }
    public bool Masked { get; set; }
    public string? ExportSha256 { get; set; }
    /// <summary>The workload client that posted the record.</summary>
    public string ClientId { get; set; } = string.Empty;
}

/// <summary>A query a person saved for a database in the SQL console (theirs only; may hold literals).</summary>
public class DbAccessSavedQuery
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Db { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Sql { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>
    /// Shared with people who currently hold an active grant on <see cref="Db"/> (the owner must be in
    /// openship-db-readers or an approver group). The full text is shared, literals included.
    /// </summary>
    public bool Shared { get; set; }
    public DateTime? SharedAt { get; set; }
    /// <summary>Optional folder/label (design 18.1).</summary>
    public string? Folder { get; set; }
}

/// <summary>A person's favorite snippet (their own, or a team snippet they can see). Design 18.1.</summary>
public class DbAccessSnippetFavorite
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid SavedQueryId { get; set; }
    public DateTime CreatedAt { get; set; }
}
