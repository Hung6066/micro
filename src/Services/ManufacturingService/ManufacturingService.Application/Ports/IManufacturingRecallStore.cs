using His.Hope.Contracts.Manufacturing;

namespace His.Hope.ManufacturingService.Application.Ports;

/// <summary>Recall reports and mock recall drills (enterprise readiness plan item 2.3).</summary>
public interface IManufacturingRecallStore
{
    /// <summary>The recall report for a lot of the tenant, or <c>null</c> when the tenant has no such lot.</summary>
    Task<RecallReportDto?> GetRecallReportAsync(Guid lotId, string tenantKey, string generatedBy, CancellationToken cancellationToken);

    Task<(RecallDrillDto? Drill, string? Error)> StartRecallDrillAsync(string tenantKey, string actor, StartRecallDrillRequest request, CancellationToken cancellationToken);

    Task<(RecallDrillDto? Drill, string? Error)> CompleteRecallDrillAsync(Guid drillId, string tenantKey, string actor, CompleteRecallDrillRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<RecallDrillDto>> GetRecallDrillsAsync(string tenantKey, Guid? lotId, string? status, int limit, int page, CancellationToken cancellationToken);

    Task<RecallDrillDto?> GetRecallDrillAsync(Guid drillId, string tenantKey, CancellationToken cancellationToken);
}
