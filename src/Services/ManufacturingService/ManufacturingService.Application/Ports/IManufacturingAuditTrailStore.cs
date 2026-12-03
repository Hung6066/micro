using System.Text.Json;
using His.Hope.Contracts.Pagination;

namespace His.Hope.ManufacturingService.Application.Ports;

/// <summary>Plan 2.2: tenant-scoped reader for the Manufacturing audit trail and its hash chain.</summary>
public interface IManufacturingAuditTrailStore
{
    Task<PagedResult<ManufacturingAuditEventDto>> GetAuditEventsAsync(string tenantKey, ManufacturingAuditEventQuery query, CancellationToken cancellationToken);
    Task<ManufacturingAuditChainVerificationDto> VerifyChainAsync(string tenantKey, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken);

    /// <summary>
    /// Plan 2.4: appends a chained "Export" row (who exported which list, with which filters, how
    /// many rows). Exports change no entity, so the save interceptor never sees them; this is the
    /// explicit write. Returns the audit row id.
    /// </summary>
    Task<Guid> RecordExportAsync(string tenantKey, string actor, ManufacturingExportAuditEntry entry, CancellationToken cancellationToken);
}

/// <summary>What one export contained. <c>Filters</c> are the query parameters the caller supplied.</summary>
public sealed record ManufacturingExportAuditEntry(
    string List,
    string Format,
    IReadOnlyDictionary<string, string> Filters,
    int RowCount,
    bool Truncated);

public sealed record ManufacturingAuditEventQuery(
    string? EntityType,
    Guid? EntityId,
    string? Actor,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Page,
    int PageSize);

/// <summary>One property change. <c>Old</c>/<c>New</c> are null for added/removed values; a value over the size limit is a marker object with its SHA-256.</summary>
public sealed record ManufacturingAuditChangeDto(string Property, JsonElement? Old, JsonElement? New);

public sealed record ManufacturingAuditEventDto(
    Guid Id,
    string Actor,
    DateTimeOffset OccurredAt,
    string EntityType,
    Guid EntityId,
    string Action,
    string Details,
    IReadOnlyList<ManufacturingAuditChangeDto> Changes,
    long? Sequence,
    string? PreviousHash,
    string? Hash);

/// <summary>Result of recomputing the tenant's chain. <c>Reason</c> names the first failure (null when verified).</summary>
public sealed record ManufacturingAuditChainVerificationDto(bool Verified, int Checked, Guid? FirstBrokenId, string? Reason);
