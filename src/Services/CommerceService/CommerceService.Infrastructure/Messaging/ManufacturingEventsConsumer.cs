using System.Text;
using System.Text.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Messaging;
using His.Hope.Infrastructure.Messaging;
using His.Hope.Messaging;
using His.Hope.SharedKernel.Protocol;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace His.Hope.CommerceService.Infrastructure.Messaging;

/// <summary>
/// Consumes Manufacturing facts on the shared manufacturing exchange:
/// product master changes (mirror) and allocation results for commerce orders.
/// Disabled unless Consumers:ManufacturingEventsEnabled is true.
/// </summary>
public sealed class ManufacturingEventsConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ManufacturingEventsConsumer> logger) : BackgroundService
{
    private const string Queue = "commerce.manufacturing-events.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Consumers:ManufacturingEventsEnabled", false)) return;

        var factory = new ConnectionFactory
        {
            HostName = configuration.GetValue("EventBus:HostName", "rabbitmq"),
            Port = configuration.GetValue("EventBus:Port", 5672),
            UserName = configuration.GetValue("EventBus:UserName", "admin"),
            Password = EventBusSecurity.GetPassword(configuration),
            DispatchConsumersAsync = true,
        }.ApplyPlatformTls(configuration);
        using var connection = factory.CreateConnection();
        using var channel = connection.CreateModel();
        channel.ExchangeDeclare(CommerceMessagingContract.ManufacturingExchange, ExchangeType.Topic, true, false);
        channel.ExchangeDeclare(HisHopeProtocolConstants.Messaging.DeadLetterExchange, ExchangeType.Topic, true, false);
        var queueExists = true;
        try { channel.QueueDeclarePassive(Queue); }
        catch (OperationInterruptedException) { queueExists = false; }
        if (queueExists)
            channel.QueueDeclare(Queue, true, false, false);
        else
            channel.QueueDeclare(Queue, true, false, false, new Dictionary<string, object>
            {
                ["x-dead-letter-exchange"] = HisHopeProtocolConstants.Messaging.DeadLetterExchange,
                ["x-dead-letter-routing-key"] = $"dlq.{Queue}",
            });
        channel.QueueBind(Queue, CommerceMessagingContract.ManufacturingExchange, CommerceMessagingContract.ProductChangedRoutingKey);
        channel.QueueBind(Queue, CommerceMessagingContract.ManufacturingExchange, CommerceMessagingContract.OrderAllocationResultRoutingKey);
        channel.BasicQos(0, 10, false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, args) =>
        {
            await Task.Yield();
            InboxDeliveryGuard? delivery = null;
            try
            {
                var routingKey = args.RoutingKey;
                IntegrationEventTransportHeaders.Validate(args.BasicProperties.Headers, routingKey);
                var content = Encoding.UTF8.GetString(args.Body.ToArray());
                using var scope = scopeFactory.CreateScope();
                var sync = scope.ServiceProvider.GetRequiredService<ICommerceManufacturingSync>();

                if (routingKey == CommerceMessagingContract.ProductChangedRoutingKey)
                {
                    var fact = JsonSerializer.Deserialize<ManufacturingProductChangedV1>(content, JsonOptions)
                        ?? throw new InvalidOperationException("product_changed_event_empty");
                    if (fact.EventId == Guid.Empty || string.IsNullOrWhiteSpace(fact.TenantKey) || string.IsNullOrWhiteSpace(fact.Sku))
                        throw new InvalidOperationException("product_changed_event_identity_missing");
                    // ADR 019 section 6: the envelope tenant decides; the payload must agree.
                    var tenantKey = CommerceEnvelopeTenant.Resolve(args.BasicProperties.Headers, fact.TenantKey);
                    delivery = await InboxDeliveryGuard.TryBeginAsync(
                        scope.ServiceProvider.GetRequiredService<IInboxStore>(), fact.EventId, Queue, stoppingToken);
                    if (delivery is not null)
                    {
                        using (HisHopeTenantScope.Begin(tenantKey))
                            await sync.ApplyProductChangedAsync(new CommerceManufacturingProductSnapshot(
                                tenantKey, fact.Sku, fact.ProductId, fact.Name, fact.BaseUomCode, fact.Active, fact.OccurredAt), stoppingToken);
                    }
                }
                else if (routingKey == CommerceMessagingContract.OrderAllocationResultRoutingKey)
                {
                    var result = JsonSerializer.Deserialize<ManufacturingOrderAllocationResultV1>(content, JsonOptions)
                        ?? throw new InvalidOperationException("allocation_result_event_empty");
                    if (result.EventId == Guid.Empty || result.OrderId == Guid.Empty || string.IsNullOrWhiteSpace(result.TenantKey))
                        throw new InvalidOperationException("allocation_result_event_identity_missing");
                    var tenantKey = CommerceEnvelopeTenant.Resolve(args.BasicProperties.Headers, result.TenantKey);
                    delivery = await InboxDeliveryGuard.TryBeginAsync(
                        scope.ServiceProvider.GetRequiredService<IInboxStore>(), result.EventId, Queue, stoppingToken);
                    if (delivery is not null)
                    {
                        var status = result.Status == CommerceOrderAllocationStatuses.Allocated
                            ? CommerceFulfillmentStatuses.Allocated
                            : CommerceFulfillmentStatuses.AllocationFailed;
                        using (HisHopeTenantScope.Begin(tenantKey))
                            await sync.ApplyAllocationResultAsync(tenantKey, result.OrderId, status, result.Reason, result.OccurredAt, stoppingToken);
                    }
                }

                if (delivery is not null)
                    await delivery.CompleteAsync(stoppingToken);
                channel.BasicAck(args.DeliveryTag, false);
            }
            catch (Exception ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogError(ex, "Could not apply manufacturing event {RoutingKey}", args.RoutingKey);
                // DLX-backed queue: never requeue indefinitely.
                channel.BasicNack(args.DeliveryTag, false, false);
            }
        };
        channel.BasicConsume(Queue, false, consumer);
        logger.LogInformation("Manufacturing events consumer listening on {Queue}", Queue);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
