using His.Hope.Contracts.Manufacturing;

namespace His.Hope.ManufacturingService.Application.Ports;

public interface IManufacturingIntegrationStore
{
    IReadOnlyList<EventReceiptDto> GetEventReceipts(string tenantKey, string? eventType, int limit);

    /// <summary>Failed outbox events of this tenant (tenant taken from the event payload), newest first.</summary>
    Task<IReadOnlyList<FailedOutboxMessageDto>> GetFailedOutboxMessagesAsync(string tenantKey, int limit, CancellationToken cancellationToken);

    /// <summary>Puts this tenant's Failed outbox events (all, or only <paramref name="ids"/>) back to Pending with a fresh attempt budget.</summary>
    Task<int> RequeueFailedOutboxMessagesAsync(string tenantKey, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken);
}
