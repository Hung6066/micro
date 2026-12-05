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
    /// Declares a durable, dead-lettered quorum queue unless it already exists. Returns true when it was created.
    /// Quorum, not classic: a classic queue lives on one RabbitMQ node and is unavailable while that node is
    /// down (the three consumer queues were migrated to quorum on 2026-12-05). The type is explicit so it does
    /// not depend on the vhost's default queue type.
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
        string deadLetterRoutingKey)
    {
        using (var probe = connection.CreateModel())
        {
            try
            {
                probe.QueueDeclarePassive(queue);
                return false;
            }
            catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == NotFound)
            {
            }
        }

        channel.QueueDeclare(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = deadLetterExchange,
            ["x-dead-letter-routing-key"] = deadLetterRoutingKey,
        });
        return true;
    }

    /// <summary>
    /// Completes when the connection or channel shuts down, or when <paramref name="stoppingToken"/> fires.
    /// </summary>
    public static Task WaitForShutdownAsync(IConnection connection, IModel channel, CancellationToken stoppingToken)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdown += (_, _) => closed.TrySetResult();
        channel.ModelShutdown += (_, _) => closed.TrySetResult();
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
