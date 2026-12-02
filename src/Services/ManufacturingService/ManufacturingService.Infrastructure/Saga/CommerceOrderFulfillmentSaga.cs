using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Commerce;
using His.Hope.Infrastructure.Saga;

namespace His.Hope.ManufacturingService.Infrastructure.Saga;

public sealed class CommerceOrderFulfillmentSagaData
{
    public CommerceOrderPlacedV1 Order { get; init; } =
        new(Guid.Empty, 1, DateTimeOffset.MinValue, Guid.Empty, string.Empty, string.Empty, 0, []);

    public List<Guid> ReservationIds { get; set; } = [];

    public CommerceOrderFulfillmentSagaData(CommerceOrderPlacedV1 order) => Order = order;

    public CommerceOrderFulfillmentSagaData() { }
}

public sealed class CommerceOrderFulfillmentSagaStep(
    ManufacturingReservationStore reservationStore) : ISagaStep<CommerceOrderFulfillmentSagaData>
{
    public async Task ExecuteAsync(CommerceOrderFulfillmentSagaData data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // ADR 019: saga steps also run from the recovery service, outside any request or consumer
        // scope; the tenant stored with the saga (taken from the message envelope) scopes the work.
        using var tenantScope = HisHopeTenantScope.Begin(data.Order.TenantKey);
        var result = await reservationStore.AllocateCommerceOrderAsync(data.Order, ct);
        if (result.Error is not null)
            throw new InvalidOperationException(result.Error);
        // A rejection is a business answer, not a failure: nothing was reserved and the
        // allocation-result event already tells Commerce why, so the saga completes.
        if (result.RejectionReason is not null)
        {
            data.ReservationIds = [];
            return;
        }

        // On redelivery, the transactional event receipt makes allocation a
        // no-op. Reload the existing allocation so compensation remains safe.
        data.ReservationIds = result.Allocations
            .SelectMany(allocation => allocation.Reservations)
            .Select(reservation => reservation.Id)
            .Distinct()
            .ToList();
        if (data.ReservationIds.Count == 0)
        {
            data.ReservationIds = reservationStore
                .GetSalesAllocations(data.Order.TenantKey, null, data.Order.OrderId, 200)
                .SelectMany(allocation => allocation.Reservations)
                .Select(reservation => reservation.Id)
                .Distinct()
                .ToList();
        }

        return;
    }

    public async Task CompensateAsync(CommerceOrderFulfillmentSagaData data, CancellationToken ct = default)
    {
        using var tenantScope = HisHopeTenantScope.Begin(data.Order.TenantKey);
        foreach (var reservationId in data.ReservationIds)
        {
            ct.ThrowIfCancellationRequested();
            var result = await reservationStore.ReleaseAsync(data.Order.TenantKey, reservationId, ct);
            if (result.Error is not null && result.Error != ManufacturingErrorCodes.ReservationNotFound)
                throw new InvalidOperationException(result.Error);
        }

        await Task.CompletedTask;
    }
}
