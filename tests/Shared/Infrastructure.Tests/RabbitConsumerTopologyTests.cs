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
        probe.Verify(m => m.Dispose(), Times.Once);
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
}
