using FluentAssertions;
using His.Hope.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace His.Hope.Infrastructure.Tests;

public class RabbitConsumerTopologyTests
{
    private static OperationInterruptedException ChannelClosed(ushort code) =>
        new(new ShutdownEventArgs(ShutdownInitiator.Peer, code, code == 404 ? "NOT_FOUND - no queue" : "ACCESS_REFUSED"));

    [Fact]
    public void Missing_queue_is_declared_on_the_working_channel_not_the_closed_probe()
    {
        var probe = new Mock<IModel>();
        probe.Setup(m => m.QueueDeclarePassive("q")).Throws(ChannelClosed(404));
        var channel = new Mock<IModel>();
        var connection = new Mock<IConnection>();
        connection.Setup(c => c.CreateModel()).Returns(probe.Object);

        RabbitConsumerTopology.EnsureDeadLetteredQueue(connection.Object, channel.Object, "q", "dlx", "dlq.q")
            .Should().BeTrue();

        channel.Verify(m => m.QueueDeclare("q", true, false, false,
            It.Is<IDictionary<string, object>>(a => (string)a["x-dead-letter-exchange"] == "dlx"
                && (string)a["x-dead-letter-routing-key"] == "dlq.q"
                && (string)a["x-queue-type"] == "quorum")), Times.Once);
        probe.Verify(m => m.QueueDeclare(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<IDictionary<string, object>>()), Times.Never);
        // One probe for the queue and one for its parking queue (which the default mock reports as existing).
        probe.Verify(m => m.Dispose(), Times.Exactly(2));
        channel.Verify(m => m.QueueBind("q.dlq", "dlx", "dlq.q", It.IsAny<IDictionary<string, object>>()), Times.Once);
    }

    [Fact]
    public void Existing_queue_is_not_redeclared()
    {
        var probe = new Mock<IModel>();
        var channel = new Mock<IModel>();
        var connection = new Mock<IConnection>();
        connection.Setup(c => c.CreateModel()).Returns(probe.Object);

        RabbitConsumerTopology.EnsureDeadLetteredQueue(connection.Object, channel.Object, "q", "dlx", "dlq.q")
            .Should().BeFalse();

        channel.Verify(m => m.QueueDeclare(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<IDictionary<string, object>>()), Times.Never);
    }

    [Fact]
    public void Access_refused_is_not_mistaken_for_a_missing_queue()
    {
        var probe = new Mock<IModel>();
        probe.Setup(m => m.QueueDeclarePassive("q")).Throws(ChannelClosed(403));
        var connection = new Mock<IConnection>();
        connection.Setup(c => c.CreateModel()).Returns(probe.Object);

        var act = () => RabbitConsumerTopology.EnsureDeadLetteredQueue(connection.Object, Mock.Of<IModel>(), "q", "dlx", "dlq.q");

        act.Should().Throw<OperationInterruptedException>().Which.ShutdownReason!.ReplyCode.Should().Be(403);
    }

    [Fact]
    public async Task Failures_are_retried_instead_of_escaping_the_background_service()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        Task RunOnce(CancellationToken _)
        {
            calls++;
            if (calls < 3) throw new InvalidOperationException("broker down");
            cts.Cancel();
            return Task.CompletedTask;
        }

        await RabbitConsumerTopology.RunUntilStoppedAsync("test", RunOnce, NullLogger.Instance, cts.Token, _ => TimeSpan.Zero);

        calls.Should().Be(3);
    }

    [Fact]
    public async Task Stops_when_the_host_stops_during_the_backoff()
    {
        using var cts = new CancellationTokenSource();
        var run = RabbitConsumerTopology.RunUntilStoppedAsync(
            "test", _ => throw new InvalidOperationException("broker down"), NullLogger.Instance, cts.Token, _ => TimeSpan.FromHours(1));

        cts.Cancel();

        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(4, 40)]
    [InlineData(50, 300)]
    public void Backoff_doubles_up_to_five_minutes(int attempt, int seconds) =>
        RabbitConsumerTopology.Backoff(attempt).Should().Be(TimeSpan.FromSeconds(seconds));
    [Fact]
    public void Missing_parking_queue_is_created_as_quorum_and_bound_to_the_dead_letter_exchange()
    {
        var probe = new Mock<IModel>();
        probe.Setup(m => m.QueueDeclarePassive("q.dlq")).Throws(ChannelClosed(404));
        var channel = new Mock<IModel>();
        var connection = new Mock<IConnection>();
        connection.Setup(c => c.CreateModel()).Returns(probe.Object);

        RabbitConsumerTopology.EnsureDeadLetteredQueue(connection.Object, channel.Object, "q", "dlx", "dlq.q")
            .Should().BeFalse();

        channel.Verify(m => m.QueueDeclare("q.dlq", true, false, false,
            It.Is<IDictionary<string, object>>(a => (string)a["x-queue-type"] == "quorum" && a.Count == 1)), Times.Once);
        channel.Verify(m => m.QueueBind("q.dlq", "dlx", "dlq.q", It.IsAny<IDictionary<string, object>>()), Times.Once);
        channel.Verify(m => m.QueueDeclare("q", It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<IDictionary<string, object>>()), Times.Never);
    }

    [Fact]
    public void Saga_queue_gets_at_least_once_dead_lettering()
    {
        var probe = new Mock<IModel>();
        probe.Setup(m => m.QueueDeclarePassive("q")).Throws(ChannelClosed(404));
        var channel = new Mock<IModel>();
        var connection = new Mock<IConnection>();
        connection.Setup(c => c.CreateModel()).Returns(probe.Object);

        RabbitConsumerTopology.EnsureDeadLetteredQueue(connection.Object, channel.Object, "q", "dlx", "dlq.q",
            atLeastOnceDeadLettering: true).Should().BeTrue();

        channel.Verify(m => m.QueueDeclare("q", true, false, false,
            It.Is<IDictionary<string, object>>(a => (string)a["x-queue-type"] == "quorum"
                && (string)a["x-dead-letter-strategy"] == "at-least-once"
                && (string)a["x-overflow"] == "reject-publish")), Times.Once);
    }

    [Fact]
    public async Task Broker_cancel_ends_the_wait_so_the_consumer_reconnects()
    {
        var connection = new Mock<IConnection>();
        connection.SetupGet(c => c.IsOpen).Returns(true);
        var channel = new Mock<IModel>();
        channel.SetupGet(c => c.IsClosed).Returns(false);
        var consumer = new RabbitMQ.Client.Events.AsyncEventingBasicConsumer(channel.Object);

        var wait = RabbitConsumerTopology.WaitForShutdownAsync(connection.Object, channel.Object, CancellationToken.None, consumer);
        wait.IsCompleted.Should().BeFalse();

        await consumer.HandleBasicCancel("ctag");

        (await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(5)))).Should().BeSameAs(wait);
    }

}
