using System.Text;
using System.Text.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Messaging;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Messaging;
using His.Hope.Messaging;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

public sealed class ManufacturingAnalyticsConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ManufacturingAnalyticsConsumer> logger) : BackgroundService
{
    private const string Exchange = CommerceMessagingContract.ManufacturingExchange;
    private const string DeadLetterExchange = HisHopeProtocolConstants.Messaging.DeadLetterExchange;
    private const string Queue = "manufacturing.analytics.v1";
    // Queue arguments are immutable in RabbitMQ: keep this routing key as the existing queue declares it.
    private const string DeadLetterRoutingKey = "dlq.manufacturing.analytics";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Consumers:AnalyticsEnabled", true))
        {
            logger.LogInformation("Manufacturing analytics consumer is disabled");
            return;
        }

        await RabbitConsumerTopology.RunUntilStoppedAsync(nameof(ManufacturingAnalyticsConsumer), ConsumeAsync, logger, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration["EventBus:HostName"] ?? "rabbitmq",
            Port = configuration.GetValue("EventBus:Port", 5672),
            UserName = configuration["EventBus:UserName"] ?? "admin",
            Password = EventBusSecurity.GetPassword(configuration),
            DispatchConsumersAsync = true
        }.ApplyPlatformTls(configuration);

        using var connection = factory.CreateConnection();
        using var channel = connection.CreateModel();
        channel.ExchangeDeclare(DeadLetterExchange, ExchangeType.Topic, durable: true, autoDelete: false);
        channel.ExchangeDeclare(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        RabbitConsumerTopology.EnsureDeadLetteredQueue(connection, channel, Queue, DeadLetterExchange, DeadLetterRoutingKey);
        channel.QueueBind(Queue, Exchange, "Manufacturing.#");
        channel.BasicQos(0, 10, false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, args) =>
        {
            await Task.Yield();
            InboxDeliveryGuard? delivery = null;
            try
            {
                var content = Encoding.UTF8.GetString(args.Body.ToArray());
                IntegrationEventTransportHeaders.Validate(
                    args.BasicProperties.Headers,
                    args.BasicProperties.Type ?? args.RoutingKey);
                using var document = JsonDocument.Parse(content);
                var aggregate = document.RootElement.TryGetProperty("transformationId", out var transformation)
                    ? transformation
                    : document.RootElement.TryGetProperty("inspectionId", out var inspection)
                        ? inspection
                        : document.RootElement.TryGetProperty("lotId", out var lot)
                            ? lot
                            : default;
                if (aggregate.ValueKind == JsonValueKind.Undefined)
                    throw new ManufacturingEventValidationException("event_missing_aggregate_id");

                if (aggregate.ValueKind != JsonValueKind.String)
                    throw new ManufacturingEventValidationException("event_aggregate_id_not_string");

                var aggregateId = aggregate.GetString();
                if (string.IsNullOrWhiteSpace(aggregateId))
                    throw new ManufacturingEventValidationException("event_empty_aggregate_id");

                if (!document.RootElement.TryGetProperty("eventId", out var eventIdElement) ||
                    eventIdElement.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(eventIdElement.GetString(), out var eventId) ||
                    eventId == Guid.Empty)
                    throw new ManufacturingEventValidationException("event_missing_event_id");

                // ADR 019 section 6: the tenant comes from the transport envelope
                // (stamped by the producer's outbox dispatcher), never from a
                // fan-out across every tenant database.
                var tenantKey = ResolveEnvelopeTenant(args.BasicProperties.Headers, document.RootElement);

                using var scope = scopeFactory.CreateScope();
                var dbFactory = scope.ServiceProvider.GetRequiredService<IManufacturingDbContextFactory>();
                var eventType = args.BasicProperties.Type ?? "Manufacturing.Unknown";
                delivery = await InboxDeliveryGuard.TryBeginAsync(
                    scope.ServiceProvider.GetRequiredService<IInboxStore>(), eventId, Queue, stoppingToken);
                if (delivery is null)
                {
                    channel.BasicAck(args.DeliveryTag, multiple: false);
                    ManufacturingMetrics.RecordConsumerProcessed(Queue);
                    return;
                }
                bool persisted;
                using (HisHopeTenantScope.Begin(tenantKey))
                {
                    persisted = await PersistReceiptForConnectionAsync(
                        await dbFactory.CreateDbContextAsync(tenantKey, stoppingToken),
                        tenantKey,
                        eventType,
                        aggregateId,
                        content,
                        stoppingToken);
                }
                if (persisted)
                    logger.LogInformation("Manufacturing event receipt persisted: {EventType}/{AggregateId}", eventType, aggregateId);

                await delivery.CompleteAsync(stoppingToken);
                channel.BasicAck(args.DeliveryTag, multiple: false);
                ManufacturingMetrics.RecordConsumerProcessed(Queue);
            }
            catch (JsonException ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogWarning(ex, "Dropping malformed manufacturing event payload");
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "malformed");
            }
            catch (ManufacturingEventValidationException ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogWarning(ex, "Dropping invalid manufacturing event payload: {Reason}", ex.Message);
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "invalid");
            }
            catch (Exception ex)
            {
                if (delivery is not null)
                    await delivery.DisposeAsync();
                logger.LogError(ex, "Failed to consume manufacturing event");
                // The queue is DLX-backed; never requeue indefinitely and create a hot loop.
                channel.BasicNack(args.DeliveryTag, multiple: false, requeue: false);
                ManufacturingMetrics.RecordConsumerFailed(Queue, "error");
            }
        };

        channel.BasicConsume(Queue, autoAck: false, consumer);
        logger.LogInformation("Manufacturing analytics consumer listening on {Queue}", Queue);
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
    /// Resolves the tenant of an integration event from the transport envelope
    /// (<see cref="IntegrationEventTransportHeaders.TenantKey"/>). A message without an
    /// envelope tenant, or whose payload names a different tenant, is rejected so it is
    /// dead-lettered instead of being applied to an arbitrary or every tenant.
    /// </summary>
    internal static string ResolveEnvelopeTenant(IDictionary<string, object>? headers, JsonElement payload)
    {
        var envelopeTenant = headers is not null &&
                             headers.TryGetValue(IntegrationEventTransportHeaders.TenantKey, out var value)
            ? value switch
            {
                string text => text,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                _ => value?.ToString()
            }
            : null;
        if (string.IsNullOrWhiteSpace(envelopeTenant))
            throw new ManufacturingEventValidationException("event_missing_tenant");
        envelopeTenant = envelopeTenant.Trim();

        if (payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("tenantKey", out var payloadTenant) &&
            payloadTenant.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(payloadTenant.GetString()) &&
            !string.Equals(payloadTenant.GetString()!.Trim(), envelopeTenant, StringComparison.Ordinal))
            throw new ManufacturingEventValidationException("event_tenant_mismatch");

        return envelopeTenant;
    }

    private static async Task<bool> PersistReceiptForConnectionAsync(
        ManufacturingDbContext db,
        string tenantKey,
        string eventType,
        string aggregateId,
        string content,
        CancellationToken cancellationToken)
    {
        await using (db)
        {
            if (await db.EventReceipts.AnyAsync(
                    x => x.EventType == eventType && x.AggregateId == aggregateId,
                    cancellationToken))
                return false;

            db.EventReceipts.Add(new ManufacturingEventReceiptEntity
            {
                Id = Guid.NewGuid(),
                TenantKey = tenantKey,
                EventType = eventType,
                AggregateId = aggregateId,
                Content = content,
                ReceivedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
    }
}

public sealed class ManufacturingEventValidationException(string message) : Exception(message);
