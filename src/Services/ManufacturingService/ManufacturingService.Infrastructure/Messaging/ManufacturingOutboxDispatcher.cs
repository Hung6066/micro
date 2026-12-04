using System.Text;
using His.Hope.Contracts.Messaging;
using His.Hope.Infrastructure.Messaging;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RabbitMQ.Client;

/// <summary>
/// Publishes <c>manufacturing_outbox_messages</c> to RabbitMQ (plan 3.4).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Each cycle claims a batch per database with <c>FOR UPDATE SKIP LOCKED</c> and moves it to
/// Processing under a lease (<see cref="ManufacturingOutboxOptions.LeaseSeconds"/>), so several
/// replicas never claim the same row.</item>
/// <item>One long-lived connection and channel in confirm mode; a batch is Completed only after the
/// broker confirmed it (<c>WaitForConfirmsOrDie</c>).</item>
/// <item>A Processing row whose lease expired (dispatcher crashed or was killed) is claimed again;
/// one that already used every attempt is marked Failed instead.</item>
/// <item>Every claim counts as an attempt. A failed attempt goes back to Pending with exponential
/// backoff; the last allowed one marks the row Failed with its error. When the broker connection is
/// lost the attempt is not counted, so an outage never dead-letters messages.</item>
/// <item>Delivery is at least once: a crash after the broker confirmed but before the row was
/// marked Completed republishes the row after its lease. Consumers deduplicate on the event id;
/// each message also carries the outbox row id as <c>message_id</c>.</item>
/// <item>Connection, database and broker failures are logged and retried
/// (<see cref="RabbitConsumerTopology.RunUntilStoppedAsync"/>); they never stop the host.</item>
/// </list>
/// </remarks>
public sealed class ManufacturingOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ManufacturingOutboxDispatcher> logger) : BackgroundService
{
    internal const string ProcessingStatus = "Processing";
    internal const string FailedStatus = "Failed";
    private const string Exchange = His.Hope.Contracts.Commerce.CommerceMessagingContract.ManufacturingExchange;
    private const int MaxRoutingKeyBytes = 255;
    private const int MaxErrorLength = 1000;

    private readonly ManufacturingOutboxOptions options = ManufacturingOutboxOptions.Read(configuration);
    private int batchLimit;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Manufacturing outbox dispatcher is disabled by configuration.");
            return;
        }

        batchLimit = options.BatchSize;
        // The gauges are refreshed on their own loop so a RabbitMQ outage still shows the backlog.
        await Task.WhenAll(
            RabbitConsumerTopology.RunUntilStoppedAsync(
                nameof(ManufacturingOutboxDispatcher), RunConnectedAsync, logger, stoppingToken),
            RefreshStatsUntilStoppedAsync(stoppingToken));
    }

    /// <summary>Opens the connection and dispatches until it closes; the caller reconnects with backoff.</summary>
    private async Task RunConnectedAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration.GetValue("EventBus:HostName", "rabbitmq"),
            Port = configuration.GetValue("EventBus:Port", 5672),
            UserName = configuration.GetValue("EventBus:UserName", "admin"),
            Password = EventBusSecurity.GetPassword(configuration),
        }.ApplyPlatformTls(configuration);

        using var connection = factory.CreateConnection("manufacturing-outbox-dispatcher");
        using var channel = connection.CreateModel();
        channel.ConfirmSelect();
        channel.ExchangeDeclare(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        logger.LogInformation("Manufacturing outbox dispatcher connected to RabbitMQ.");

        while (!stoppingToken.IsCancellationRequested)
        {
            if (!connection.IsOpen || channel.IsClosed)
                return;

            int claimed;
            try
            {
                claimed = await DispatchCycleAsync(connection, channel, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OutboxBrokerException ex)
            {
                // Publish the next rows one at a time until one succeeds, so a single message the
                // broker refuses does not use up the attempts of the rows batched with it.
                batchLimit = 1;
                logger.LogWarning(ex.InnerException, "Manufacturing outbox batch was not confirmed by RabbitMQ; reconnecting.");
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Manufacturing outbox dispatch cycle failed; retrying.");
                await DelayAsync(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            if (claimed == 0)
                await DelayAsync(TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds), stoppingToken);
        }
    }

    private async Task<int> DispatchCycleAsync(IConnection connection, IModel channel, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IManufacturingDbContextFactory>();
        var claimed = 0;
        foreach (var connectionName in dbFactory.GetRegisteredConnectionNames())
        {
            await using var db = await dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
            claimed += await DispatchBatchAsync(db, connectionName, connection, channel, cancellationToken);
        }

        return claimed;
    }

    private async Task<int> DispatchBatchAsync(
        ManufacturingDbContext db,
        string connectionName,
        IConnection connection,
        IModel channel,
        CancellationToken cancellationToken)
    {
        await DeadLetterExhaustedLeasesAsync(db, connectionName, cancellationToken);
        var claimed = await ClaimAsync(db, batchLimit, cancellationToken);
        if (claimed.Count == 0)
            return 0;

        var reclaimed = claimed.Count(x => x.PreviousStatus == ProcessingStatus);
        if (reclaimed > 0)
        {
            ManufacturingMetrics.RecordOutboxReclaimed(reclaimed);
            logger.LogWarning(
                "Reclaimed {Count} manufacturing outbox messages whose Processing lease expired in {ConnectionName}.",
                reclaimed,
                connectionName);
        }

        var handled = new HashSet<Guid>();
        var sent = new List<ClaimedOutboxMessage>(claimed.Count);
        try
        {
            foreach (var message in claimed)
            {
                if (Unpublishable(message) is { } reason)
                {
                    handled.Add(message.Id);
                    await RecordFailedAttemptAsync(db, message, reason, connectionName, CancellationToken.None);
                    continue;
                }

                var properties = channel.CreateBasicProperties();
                properties.Persistent = true;
                properties.ContentType = "application/json";
                properties.Type = message.Type;
                properties.MessageId = message.Id.ToString("D");
                properties.Headers = IntegrationEventTransportHeaders.Create(message.Type, message.Content);
                handled.Add(message.Id);
                sent.Add(message);
                channel.BasicPublish(Exchange, message.Type, mandatory: false, properties, Encoding.UTF8.GetBytes(message.Content));
            }

            if (sent.Count > 0)
                channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(options.ConfirmTimeoutSeconds));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Rows never handed to the broker were not attempted.
            await ReleaseUncountedAsync(db, claimed.Where(x => !handled.Contains(x.Id)).Select(x => x.Id).ToArray());
            if (!connection.IsOpen)
            {
                // Lost connection: the outcome says nothing about the messages, keep their attempts.
                await ReleaseUncountedAsync(db, sent.Select(x => x.Id).ToArray());
            }
            else
            {
                foreach (var message in sent)
                    await RecordFailedAttemptAsync(db, message, ex.Message, connectionName, CancellationToken.None);
            }

            throw new OutboxBrokerException(ex);
        }

        if (sent.Count > 0)
        {
            var ids = sent.Select(x => x.Id).ToArray();
            var now = DateTime.UtcNow;
            await db.OutboxMessages
                .Where(x => ids.Contains(x.Id) && x.Status == ProcessingStatus)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, ManufacturingStatusCodes.Completed)
                    .SetProperty(x => x.ProcessedOn, now)
                    .SetProperty(x => x.Error, (string?)null)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null)
                    .SetProperty(x => x.NextAttemptAt, (DateTime?)null),
                    CancellationToken.None);
            foreach (var message in sent)
                ManufacturingMetrics.RecordOutboxPublished(message.Type);
            batchLimit = options.BatchSize;
            logger.LogInformation(
                "Published {Count} manufacturing outbox messages from {ConnectionName}.",
                sent.Count,
                connectionName);
        }

        return claimed.Count;
    }

    /// <summary>
    /// Claims up to <paramref name="limit"/> due rows: Pending rows whose backoff has passed and
    /// Processing rows whose lease expired. One statement, so it needs no explicit transaction
    /// (the context's retrying execution strategy refuses user transactions).
    /// </summary>
    private async Task<List<ClaimedOutboxMessage>> ClaimAsync(ManufacturingDbContext db, int limit, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQueryRaw<ClaimedOutboxMessage>(
                """
                WITH due AS (
                    SELECT id, status AS previous_status
                    FROM manufacturing_outbox_messages
                    WHERE (status = 'Pending' AND (next_attempt_at IS NULL OR next_attempt_at <= now()))
                       OR (status = 'Processing' AND (locked_until IS NULL OR locked_until <= now()) AND retry_count < @max_attempts)
                    ORDER BY occurred_on
                    LIMIT @limit
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE manufacturing_outbox_messages AS m
                SET status = 'Processing',
                    locked_until = now() + make_interval(secs => @lease_seconds),
                    retry_count = m.retry_count + 1
                FROM due
                WHERE m.id = due.id
                RETURNING m.id AS "Id", m.type AS "Type", m.content AS "Content", m.occurred_on AS "OccurredOn",
                          m.retry_count AS "RetryCount", due.previous_status AS "PreviousStatus"
                """,
                new NpgsqlParameter("max_attempts", options.MaxAttempts),
                new NpgsqlParameter("limit", limit),
                new NpgsqlParameter("lease_seconds", (double)options.LeaseSeconds))
            .ToListAsync(cancellationToken);
        rows.Sort((left, right) => left.OccurredOn.CompareTo(right.OccurredOn));
        return rows;
    }

    /// <summary>A Processing row whose lease expired after its last allowed attempt is not retried again.</summary>
    private async Task DeadLetterExhaustedLeasesAsync(ManufacturingDbContext db, string connectionName, CancellationToken cancellationToken)
    {
        var types = await db.Database.SqlQueryRaw<string>(
                """
                UPDATE manufacturing_outbox_messages
                SET status = 'Failed',
                    locked_until = NULL,
                    error = left('outbox_lease_expired_after_last_attempt' || coalesce(': ' || error, ''), 1000)
                WHERE status = 'Processing'
                  AND (locked_until IS NULL OR locked_until <= now())
                  AND retry_count >= @max_attempts
                RETURNING type AS "Value"
                """,
                new NpgsqlParameter("max_attempts", options.MaxAttempts))
            .ToListAsync(cancellationToken);
        foreach (var type in types)
        {
            ManufacturingMetrics.RecordOutboxDeadLettered(type);
            logger.LogError(
                "Manufacturing outbox message of type {Type} in {ConnectionName} was marked Failed: its lease expired after the last attempt.",
                type,
                connectionName);
        }
    }

    private async Task RecordFailedAttemptAsync(
        ManufacturingDbContext db,
        ClaimedOutboxMessage message,
        string reason,
        string connectionName,
        CancellationToken cancellationToken)
    {
        var error = reason.Length > MaxErrorLength ? reason[..MaxErrorLength] : reason;
        ManufacturingMetrics.RecordOutboxPublishFailure(message.Type);
        if (message.RetryCount >= options.MaxAttempts)
        {
            await db.OutboxMessages
                .Where(x => x.Id == message.Id && x.Status == ProcessingStatus)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, FailedStatus)
                    .SetProperty(x => x.Error, error)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null)
                    .SetProperty(x => x.NextAttemptAt, (DateTime?)null),
                    cancellationToken);
            ManufacturingMetrics.RecordOutboxDeadLettered(message.Type);
            logger.LogError(
                "Manufacturing outbox message {MessageId} ({Type}) from {ConnectionName} was marked Failed after {Attempts} attempts: {Error}",
                message.Id,
                message.Type,
                connectionName,
                message.RetryCount,
                error);
            return;
        }

        var nextAttemptAt = DateTime.UtcNow.Add(options.RetryDelay(message.RetryCount));
        await db.OutboxMessages
            .Where(x => x.Id == message.Id && x.Status == ProcessingStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, ManufacturingStatusCodes.Pending)
                .SetProperty(x => x.Error, error)
                .SetProperty(x => x.LockedUntil, (DateTime?)null)
                .SetProperty(x => x.NextAttemptAt, nextAttemptAt),
                cancellationToken);
        logger.LogWarning(
            "Could not publish manufacturing outbox message {MessageId} ({Type}) from {ConnectionName} (attempt {Attempt} of {MaxAttempts}); retrying at {NextAttemptAt:O}: {Error}",
            message.Id,
            message.Type,
            connectionName,
            message.RetryCount,
            options.MaxAttempts,
            nextAttemptAt,
            error);
    }

    /// <summary>Returns claimed rows to Pending without counting the claim as an attempt.</summary>
    private static async Task ReleaseUncountedAsync(ManufacturingDbContext db, Guid[] ids)
    {
        if (ids.Length == 0)
            return;
        await db.OutboxMessages
            .Where(x => ids.Contains(x.Id) && x.Status == ProcessingStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, ManufacturingStatusCodes.Pending)
                .SetProperty(x => x.RetryCount, x => x.RetryCount > 0 ? x.RetryCount - 1 : 0)
                .SetProperty(x => x.LockedUntil, (DateTime?)null),
                CancellationToken.None);
    }

    /// <summary>Problems of the message itself, which no retry can fix.</summary>
    internal static string? Unpublishable(ClaimedOutboxMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.Type))
            return "outbox_message_type_missing";
        if (Encoding.UTF8.GetByteCount(message.Type) > MaxRoutingKeyBytes)
            return "outbox_routing_key_too_long";
        return null;
    }

    private async Task RefreshStatsUntilStoppedAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbFactory = scope.ServiceProvider.GetRequiredService<IManufacturingDbContextFactory>();
                foreach (var connectionName in dbFactory.GetRegisteredConnectionNames())
                {
                    await using var db = await dbFactory.CreateDbContextForConnectionAsync(connectionName, stoppingToken);
                    var stats = (await db.Database.SqlQueryRaw<OutboxStatsRow>(
                            """
                            SELECT count(*) FILTER (WHERE status = 'Pending') AS "Pending",
                                   count(*) FILTER (WHERE status = 'Processing') AS "Processing",
                                   count(*) FILTER (WHERE status = 'Failed') AS "Failed",
                                   min(occurred_on) FILTER (WHERE status = 'Pending') AS "OldestPendingOccurredOn"
                            FROM manufacturing_outbox_messages
                            WHERE status IN ('Pending', 'Processing', 'Failed')
                            """)
                        .ToListAsync(stoppingToken)).Single();
                    ManufacturingMetrics.SetOutboxSnapshot(
                        connectionName,
                        new ManufacturingMetrics.OutboxSnapshot(stats.Pending, stats.Processing, stats.Failed, stats.OldestPendingOccurredOn));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not refresh the manufacturing outbox gauges.");
            }

            await DelayAsync(TimeSpan.FromSeconds(options.StatsIntervalSeconds), stoppingToken);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal sealed class ClaimedOutboxMessage
    {
        public Guid Id { get; set; }
        public string Type { get; set; } = "";
        public string Content { get; set; } = "";
        public DateTime OccurredOn { get; set; }
        public int RetryCount { get; set; }
        public string PreviousStatus { get; set; } = "";
    }

    internal sealed class OutboxStatsRow
    {
        public long Pending { get; set; }
        public long Processing { get; set; }
        public long Failed { get; set; }
        public DateTime? OldestPendingOccurredOn { get; set; }
    }

    private sealed class OutboxBrokerException(Exception inner)
        : Exception("RabbitMQ did not confirm the manufacturing outbox batch.", inner);
}
