using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace His.Hope.Infrastructure.Messaging;

/// <summary>
/// Queue setup and run loop shared by the hand-written RabbitMQ consumers.
/// </summary>
public static class RabbitConsumerTopology
{
    private const ushort NotFound = 404;

    /// <summary>
    /// Declares a durable, dead-lettered quorum queue unless it already exists, and its parking queue
    /// (<see cref="ParkingQueueName"/>). Returns true when the main queue was created.
    /// Quorum, not classic: a classic queue lives on one RabbitMQ node and is unavailable while that node is
    /// down (the three consumer queues were migrated to quorum on 2026-12-05). The type is explicit so it does
    /// not depend on the vhost's default queue type.
    /// The parking queue receives what the consumer rejects (<c>nack</c> without requeue). Before it existed
    /// nothing was bound to the dead-letter exchange and rejected messages were dropped.
    /// <paramref name="atLeastOnceDeadLettering"/> (saga queues): RabbitMQ keeps a rejected message until the
    /// parking queue has confirmed it, instead of the default at-most-once dead-lettering. Only applied when the
    /// queue is created, because queue arguments cannot change in place.
    /// The existence probe runs on its own channel: RabbitMQ closes the channel a failed passive declare ran
    /// on, so probing on <paramref name="channel"/> would make every later call on it fail with the probe's
    /// 404. An existing queue is left as it is, because redeclaring it with different arguments is refused.
    /// Errors other than "queue not found" (for example 403 ACCESS_REFUSED) are rethrown.
    /// </summary>
    public static bool EnsureDeadLetteredQueue(
        IConnection connection,
        IModel channel,
        string queue,
        string deadLetterExchange,
        string deadLetterRoutingKey,
        bool atLeastOnceDeadLettering = false)
    {
        var created = false;
        if (!QueueExists(connection, queue))
        {
            var arguments = new Dictionary<string, object>
            {
                ["x-queue-type"] = "quorum",
                ["x-dead-letter-exchange"] = deadLetterExchange,
                ["x-dead-letter-routing-key"] = deadLetterRoutingKey,
            };
            if (atLeastOnceDeadLettering)
            {
                arguments["x-dead-letter-strategy"] = "at-least-once";
                arguments["x-overflow"] = "reject-publish";
            }
            channel.QueueDeclare(queue, durable: true, exclusive: false, autoDelete: false, arguments);
            created = true;
        }

        var parking = ParkingQueueName(queue);
        if (!QueueExists(connection, parking))
        {
            channel.QueueDeclare(parking, durable: true, exclusive: false, autoDelete: false,
                new Dictionary<string, object> { ["x-queue-type"] = "quorum" });
        }
        channel.QueueBind(parking, deadLetterExchange, deadLetterRoutingKey);
        return created;
    }

    /// <summary>Name of the queue that holds the dead letters of <paramref name="queue"/>.</summary>
    public static string ParkingQueueName(string queue) => queue + ".dlq";

    private static bool QueueExists(IConnection connection, string queue)
    {
        using var probe = connection.CreateModel();
        try
        {
            probe.QueueDeclarePassive(queue);
            return true;
        }
        catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == NotFound)
        {
            return false;
        }
    }

    /// <summary>
    /// Completes when the connection or channel shuts down, when the broker cancels
    /// <paramref name="consumer"/> (basic.cancel, e.g. its queue was deleted), or when
    /// <paramref name="stoppingToken"/> fires. Without the cancel hook a consumer whose queue was deleted kept
    /// its connection open and silently received nothing.
    /// </summary>
    public static Task WaitForShutdownAsync(
        IConnection connection,
        IModel channel,
        CancellationToken stoppingToken,
        AsyncDefaultBasicConsumer? consumer = null)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdown += (_, _) => closed.TrySetResult();
        channel.ModelShutdown += (_, _) => closed.TrySetResult();
        if (consumer is not null)
        {
            consumer.ConsumerCancelled += (_, _) =>
            {
                closed.TrySetResult();
                return Task.CompletedTask;
            };
        }
        if (!connection.IsOpen || channel.IsClosed) closed.TrySetResult();
        stoppingToken.Register(() => closed.TrySetResult());
        return closed.Task;
    }

    /// <summary>
    /// Runs <paramref name="runOnce"/> (connect, declare, consume until the connection drops) until the host
    /// stops. A failure is logged and retried with backoff instead of escaping the BackgroundService, which
    /// with BackgroundServiceExceptionBehavior.StopHost would stop the whole API over one queue.
    /// </summary>
    public static async Task RunUntilStoppedAsync(
        string consumerName,
        Func<CancellationToken, Task> runOnce,
        ILogger logger,
        CancellationToken stoppingToken,
        Func<int, TimeSpan>? backoff = null)
    {
        backoff ??= Backoff;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await runOnce(stoppingToken);
                if (stoppingToken.IsCancellationRequested) return;
                failures = 0;
                logger.LogWarning("{Consumer}: RabbitMQ connection closed, reconnecting", consumerName);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failures++;
                logger.LogError(ex, "{Consumer}: RabbitMQ setup or consume failed (attempt {Attempt}), retrying in {Delay}",
                    consumerName, failures, backoff(failures));
            }

            try
            {
                await Task.Delay(failures == 0 ? backoff(1) : backoff(failures), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>5 s, 10 s, 20 s ... capped at 5 minutes.</summary>
    public static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Clamp(attempt - 1, 0, 6))));
}
