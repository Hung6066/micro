using System.Text;
using System.Text.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Messaging;
using His.Hope.Infrastructure.Messaging;
using His.Hope.Infrastructure.Saga;
using His.Hope.Messaging;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.ManufacturingService.Infrastructure.Saga;
using His.Hope.SharedKernel.Protocol;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

public sealed class CommerceOrderConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<CommerceOrderConsumer> logger) : BackgroundService
{
    private const string Exchange = CommerceMessagingContract.ManufacturingExchange;
    private const string DeadLetterExchange = HisHopeProtocolConstants.Messaging.DeadLetterExchange;
    private const string Queue = "manufacturing.commerce-orders.v1";
    private const string RoutingKey = CommerceMessagingContract.OrderPlacedRoutingKey;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Consumers:CommerceOrdersEnabled", false))
        {
            logger.LogInformation("Commerce order consumer is disabled");
            return;
        }

        await RabbitConsumerTopology.RunUntilStoppedAsync(nameof(CommerceOrderConsumer), ConsumeAsync, logger, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration["EventBus:HostName"] ?? "rabbitmq",
            Port = configuration.GetValue("EventBus:Port", 5672),
            UserName = configuration["EventBus:UserName"] ?? "admin",
            Password = EventBusSecurity.GetPassword(configuration),
            DispatchConsumersAsync = true,
        }.ApplyPlatformTls(configuration);

        using var connection = factory.CreateConnection();
        using var channel = connection.CreateModel();
        channel.ExchangeDeclare(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        channel.ExchangeDeclare(DeadLetterExchange, ExchangeType.Topic, durable: true, autoDelete: false);
        // Queue arguments are immutable in RabbitMQ: an existing queue keeps its DLQ routing key.
        RabbitConsumerTopology.EnsureDeadLetteredQueue(
            connection, channel, Queue, DeadLetterExchange, $"dlq.{RoutingKey}");
        channel.QueueBind(Queue, Exchange, RoutingKey);
        // Cancellations share the queue so one consumer, under one per-order lock, sees both events.
        channel.QueueBind(Queue, Exchange, CommerceMessagingContract.OrderCancelledRoutingKey);
        // Plan 2.3: shipments share the queue too, so a shipment is applied after the allocation of
        // the same order that was published before it.
        channel.QueueBind(Queue, Exchange, CommerceMessagingContract.OrderShippedRoutingKey);
        channel.BasicQos(0, 10, false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, args) =>
        {
            await Task.Yield();
            InboxDeliveryGuard? delivery = null;
            try
            {
                var content = Encoding.UTF8.GetString(args.Body.ToArray());
                if (string.Equals(args.RoutingKey, CommerceMessagingContract.OrderCancelledRoutingKey, StringComparison.Ordinal))
                {
                    await HandleCancellationAsync(args.BasicProperties.Headers, content, stoppingToken);
                    channel.BasicAck(args.DeliveryTag, multiple: false);
                    ManufacturingMetrics.RecordConsumerProcessed(Queue);
                    return;
                }

                if (string.Equals(args.RoutingKey, CommerceMessagingContract.OrderShippedRoutingKey, StringComparison.Ordinal))
                {
                    await HandleShipmentAsync(args.BasicProperties.Headers, content, stoppingToken);
                    channel.BasicAck(args.DeliveryTag, multiple: false);
                    ManufacturingMetrics.RecordConsumerProcessed(Queue);
                    return;
                }

                IntegrationEventTransportHeaders.Validate(
                    args.BasicProperties.Headers,
                    CommerceMessagingContract.OrderPlacedRoutingKey);
                var order = JsonSerializer.Deserialize<CommerceOrderPlacedV1>(content, JsonOptions)
                    ?? throw new InvalidOperationException("commerce_order_event_empty");
                if (order.EventId == Guid.Empty || order.OrderId == Guid.Empty)
                    throw new InvalidOperationException("commerce_order_event_identity_missing");
                var tenantKey = ResolveOrderTenant(args.BasicProperties.Headers, content, order);

                using var scope = scopeFactory.CreateScope();
                delivery = await InboxDeliveryGuard.TryBeginAsync(
                    scope.ServiceProvider.GetRequiredService<IInboxStore>(), order.EventId, Queue, stoppingToken);
                if (delivery is null)
                {
                    channel.BasicAck(args.DeliveryTag, multiple: false);
                    ManufacturingMetrics.RecordConsumerProcessed(Queue);
                    return;
                }
                var saga = scope.ServiceProvider
                    .GetRequiredService<PersistentSagaOrchestrator<CommerceOrderFulfillmentSagaData>>();
                // ADR 019 section 6: all tenant work for this message runs in the envelope tenant's
                // scope, so the app.tenant_key interceptor and the audit checks see that tenant.
                using (HisHopeTenantScope.Begin(tenantKey))
                {
                    await saga.ExecuteAsync(
                        order.OrderId,
                        new CommerceOrderFulfillmentSagaData(order),
                        new SagaExecutionMetadata(
                            tenantKey,
                            order.CorrelationId ?? order.EventId.ToString("D"),
                            order.CausationId,
                            $"{CommerceMessagingContract.OrderPlacedRoutingKey}:{order.OrderId:D}"),
                        stoppingToken);
                }

                await delivery.CompleteAsync(stoppingToken);
                channel.BasicAck(args.DeliveryTag, multiple: false);
                ManufacturingMetrics.RecordConsumerProcessed(Queue);
                logger.LogInformation("Commerce order {OrderId} fulfillment saga accepted", order.OrderId);
            }
            catch (JsonException ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogWarning(ex, "Dropping malformed Commerce order event");
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "malformed");
            }
            catch (ManufacturingEventValidationException ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogWarning(ex, "Dropping Commerce order event without a valid envelope tenant: {Reason}", ex.Message);
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "invalid");
            }
            catch (InvalidOperationException ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogWarning(ex, "Dropping invalid Commerce order event");
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "invalid");
            }
            catch (Exception ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogError(ex, "Failed to process Commerce order event");
                // The queue is DLX-backed; never requeue indefinitely and create a hot loop.
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "error");
            }
        };

        channel.BasicConsume(Queue, autoAck: false, consumer);
        logger.LogInformation("Commerce order consumer listening on {Queue}", Queue);
        ManufacturingMetrics.SetConsumerConnected(Queue, connected: true);
        try
        {
            await RabbitConsumerTopology.WaitForShutdownAsync(connection, channel, stoppingToken, consumer);
        }
        finally
        {
            ManufacturingMetrics.SetConsumerConnected(Queue, connected: false);
        }
    }

    /// <summary>
    /// Releases the stock held for a cancelled order; a redelivered event is a no-op (inbox, then
    /// the cancellation receipt).
    /// </summary>
    private async Task HandleCancellationAsync(
        IDictionary<string, object>? headers,
        string content,
        CancellationToken stoppingToken)
    {
        IntegrationEventTransportHeaders.Validate(headers, CommerceMessagingContract.OrderCancelledRoutingKey);
        var cancelled = JsonSerializer.Deserialize<CommerceOrderCancelledV1>(content, JsonOptions)
            ?? throw new InvalidOperationException("commerce_order_cancelled_event_empty");
        if (cancelled.EventId == Guid.Empty || cancelled.OrderId == Guid.Empty)
            throw new InvalidOperationException("commerce_order_cancelled_event_identity_missing");

        using var document = JsonDocument.Parse(content);
        var tenantKey = ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, document.RootElement);
        if (!string.Equals(cancelled.TenantKey?.Trim(), tenantKey, StringComparison.Ordinal))
            throw new ManufacturingEventValidationException("event_tenant_mismatch");

        using var scope = scopeFactory.CreateScope();
        var delivery = await InboxDeliveryGuard.TryBeginAsync(
            scope.ServiceProvider.GetRequiredService<IInboxStore>(), cancelled.EventId, Queue, stoppingToken);
        if (delivery is null)
            return;

        try
        {
            int released;
            using (HisHopeTenantScope.Begin(tenantKey))
            {
                released = await scope.ServiceProvider
                    .GetRequiredService<ManufacturingReservationStore>()
                    .ReleaseCommerceOrderAsync(cancelled, stoppingToken);
            }

            logger.LogInformation(
                "Commerce order {OrderId} cancelled: released {ReservationCount} reservation(s)",
                cancelled.OrderId, released);
            await delivery.CompleteAsync(stoppingToken);
        }
        catch
        {
            await delivery.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Records which lots left the factory to which customer (plan 2.3, recall report "shipped").
    /// A redelivered event is a no-op (inbox, then the shipment receipt).
    /// </summary>
    private async Task HandleShipmentAsync(
        IDictionary<string, object>? headers,
        string content,
        CancellationToken stoppingToken)
    {
        IntegrationEventTransportHeaders.Validate(headers, CommerceMessagingContract.OrderShippedRoutingKey);
        var shipped = JsonSerializer.Deserialize<CommerceOrderShippedV1>(content, JsonOptions)
            ?? throw new InvalidOperationException("commerce_order_shipped_event_empty");
        if (shipped.EventId == Guid.Empty || shipped.OrderId == Guid.Empty)
            throw new InvalidOperationException("commerce_order_shipped_event_identity_missing");

        using var document = JsonDocument.Parse(content);
        var tenantKey = ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, document.RootElement);
        if (!string.Equals(shipped.TenantKey?.Trim(), tenantKey, StringComparison.Ordinal))
            throw new ManufacturingEventValidationException("event_tenant_mismatch");

        using var scope = scopeFactory.CreateScope();
        var delivery = await InboxDeliveryGuard.TryBeginAsync(
            scope.ServiceProvider.GetRequiredService<IInboxStore>(), shipped.EventId, Queue, stoppingToken);
        if (delivery is null)
            return;

        try
        {
            int recorded;
            using (HisHopeTenantScope.Begin(tenantKey))
            {
                recorded = await scope.ServiceProvider
                    .GetRequiredService<ManufacturingLotShipmentStore>()
                    .RecordCommerceShipmentAsync(shipped, stoppingToken);
            }

            logger.LogInformation(
                "Commerce order {OrderId} shipped: recorded {ShipmentRowCount} lot shipment row(s)",
                shipped.OrderId, recorded);
            await delivery.CompleteAsync(stoppingToken);
        }
        catch
        {
            await delivery.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The tenant comes from the transport envelope (<see cref="IntegrationEventTransportHeaders.TenantKey"/>),
    /// stamped by the producer, never from the business payload alone. A message without it, or
    /// whose payload names another tenant, is rejected to the dead-letter queue.
    /// </summary>
    internal static string ResolveOrderTenant(IDictionary<string, object>? headers, string content, CommerceOrderPlacedV1 order)
    {
        using var document = JsonDocument.Parse(content);
        var tenantKey = ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, document.RootElement);
        if (!string.Equals(order.TenantKey?.Trim(), tenantKey, StringComparison.Ordinal))
            throw new ManufacturingEventValidationException("event_tenant_mismatch");
        return tenantKey;
    }
}
