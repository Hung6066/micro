using System.Collections.Concurrent;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using FluentAssertions;
using His.Hope.ManufacturingService.Domain;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Testcontainers.PostgreSql;
using Xunit;

/// <summary>
/// Plan 3.4: the outbox dispatcher against real PostgreSQL and RabbitMQ.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class ManufacturingOutboxDispatcherTests(ManufacturingOutboxDispatcherTests.Containers containers)
    : IClassFixture<ManufacturingOutboxDispatcherTests.Containers>, IAsyncLifetime
{
    private const string Exchange = "his-hope.manufacturing";
    private const string TestEventType = "Manufacturing.OutboxDispatcherTest.v1";

    private readonly ConcurrentQueue<string> received = new();
    private IConnection? listenerConnection;
    private IModel? listenerChannel;

    public async Task InitializeAsync()
    {
        await using (var db = containers.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("DELETE FROM manufacturing_outbox_messages");

        listenerConnection = containers.CreateRabbitConnectionFactory().CreateConnection();
        listenerChannel = listenerConnection.CreateModel();
        listenerChannel.ExchangeDeclare(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        var queue = listenerChannel.QueueDeclare(string.Empty, durable: false, exclusive: true, autoDelete: true).QueueName;
        listenerChannel.QueueBind(queue, Exchange, "Manufacturing.OutboxDispatcherTest.#");
        var consumer = new EventingBasicConsumer(listenerChannel);
        consumer.Received += (_, args) => received.Enqueue(args.BasicProperties.MessageId);
        listenerChannel.BasicConsume(queue, autoAck: true, consumer);
    }

    public Task DisposeAsync()
    {
        listenerChannel?.Dispose();
        listenerConnection?.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Two_dispatchers_never_publish_the_same_row()
    {
        var ids = Enumerable.Range(0, 300).Select(_ => Guid.NewGuid()).ToArray();
        await using (var db = containers.CreateDbContext())
        {
            var occurredOn = DateTime.UtcNow.AddMinutes(-5);
            foreach (var (id, index) in ids.Select((id, index) => (id, index)))
                db.OutboxMessages.Add(NewMessage(id, occurredOn.AddMilliseconds(index)));
            await db.SaveChangesAsync();
        }

        await using var first = await containers.StartDispatcherAsync(new() { ["Outbox:BatchSize"] = "7" });
        await using var second = await containers.StartDispatcherAsync(new() { ["Outbox:BatchSize"] = "7" });

        await EventuallyAsync(async () =>
        {
            await using var db = containers.CreateDbContext();
            return await db.OutboxMessages.CountAsync(x => x.Status == ManufacturingStatusCodes.Completed) == ids.Length &&
                received.Count >= ids.Length;
        }, TimeSpan.FromSeconds(60));
        await Task.Delay(500);

        received.Should().HaveCount(ids.Length, "every row is published exactly once");
        received.Should().OnlyHaveUniqueItems();
        received.Select(Guid.Parse).Should().BeEquivalentTo(ids);
        await using (var db = containers.CreateDbContext())
        {
            // Each row was claimed exactly once: the claim counts one attempt.
            (await db.OutboxMessages.Where(x => ids.Contains(x.Id)).Select(x => x.RetryCount).Distinct().ToListAsync())
                .Should().Equal(1);
            (await db.OutboxMessages.CountAsync(x => x.LockedUntil != null || x.ProcessedOn == null)).Should().Be(0);
        }
    }

    [Fact]
    public async Task Stale_processing_row_is_reclaimed_and_a_live_lease_is_left_alone()
    {
        var stale = Guid.NewGuid();
        var leased = Guid.NewGuid();
        var exhausted = Guid.NewGuid();
        await using (var db = containers.CreateDbContext())
        {
            var occurredOn = DateTime.UtcNow.AddMinutes(-10);
            db.OutboxMessages.Add(NewMessage(stale, occurredOn, ManufacturingOutboxDispatcher.ProcessingStatus, 1, DateTime.UtcNow.AddMinutes(-1)));
            db.OutboxMessages.Add(NewMessage(leased, occurredOn, ManufacturingOutboxDispatcher.ProcessingStatus, 1, DateTime.UtcNow.AddMinutes(10)));
            // Lease expired after the last allowed attempt (MaxAttempts 3): not retried again.
            db.OutboxMessages.Add(NewMessage(exhausted, occurredOn, ManufacturingOutboxDispatcher.ProcessingStatus, 3, DateTime.UtcNow.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }

        await using var dispatcher = await containers.StartDispatcherAsync(new() { ["Outbox:MaxAttempts"] = "3" });

        await EventuallyAsync(async () =>
        {
            await using var db = containers.CreateDbContext();
            return await db.OutboxMessages.AnyAsync(x => x.Id == stale && x.Status == ManufacturingStatusCodes.Completed) &&
                await db.OutboxMessages.AnyAsync(x => x.Id == exhausted && x.Status == ManufacturingOutboxDispatcher.FailedStatus);
        }, TimeSpan.FromSeconds(30));
        await Task.Delay(1000);

        await using (var db = containers.CreateDbContext())
        {
            var reclaimed = await db.OutboxMessages.SingleAsync(x => x.Id == stale);
            reclaimed.RetryCount.Should().Be(2);
            reclaimed.LockedUntil.Should().BeNull();
            var stillLeased = await db.OutboxMessages.SingleAsync(x => x.Id == leased);
            stillLeased.Status.Should().Be(ManufacturingOutboxDispatcher.ProcessingStatus);
            stillLeased.RetryCount.Should().Be(1);
            var dead = await db.OutboxMessages.SingleAsync(x => x.Id == exhausted);
            dead.Error.Should().StartWith("outbox_lease_expired_after_last_attempt");
        }

        received.Should().Equal(stale.ToString("D"));
    }

    [Fact]
    public async Task Poison_row_ends_as_failed_after_max_attempts_without_blocking_the_others()
    {
        var poison = Guid.NewGuid();
        var good = Guid.NewGuid();
        await using (var db = containers.CreateDbContext())
        {
            var occurredOn = DateTime.UtcNow.AddMinutes(-5);
            // 115 characters (fits the column) but 275 UTF-8 bytes: longer than an AMQP routing key may be.
            var poisonMessage = NewMessage(poison, occurredOn);
            poisonMessage.Type = "Manufacturing.OutboxDispatcherTest." + new string('ệ', 80);
            db.OutboxMessages.Add(poisonMessage);
            db.OutboxMessages.Add(NewMessage(good, occurredOn.AddSeconds(1)));
            await db.SaveChangesAsync();
        }

        await using var dispatcher = await containers.StartDispatcherAsync(new() { ["Outbox:MaxAttempts"] = "3" });

        await EventuallyAsync(async () =>
        {
            await using var db = containers.CreateDbContext();
            return await db.OutboxMessages.AnyAsync(x => x.Id == poison && x.Status == ManufacturingOutboxDispatcher.FailedStatus) &&
                await db.OutboxMessages.AnyAsync(x => x.Id == good && x.Status == ManufacturingStatusCodes.Completed);
        }, TimeSpan.FromSeconds(30));
        await Task.Delay(1000);

        await using (var db = containers.CreateDbContext())
        {
            var failed = await db.OutboxMessages.SingleAsync(x => x.Id == poison);
            failed.RetryCount.Should().Be(3);
            failed.Error.Should().Be("outbox_routing_key_too_long");
            failed.LockedUntil.Should().BeNull();
            failed.NextAttemptAt.Should().BeNull();
        }

        received.Should().Equal(good.ToString("D"));
    }

    private static ManufacturingOutboxMessageEntity NewMessage(
        Guid id,
        DateTime occurredOn,
        string status = ManufacturingStatusCodes.Pending,
        int retryCount = 0,
        DateTime? lockedUntil = null) =>
        new()
        {
            Id = id,
            Type = TestEventType,
            Content = $$"""{"eventId":"{{id:D}}","tenantKey":"tenant-outbox"}""",
            OccurredOn = occurredOn,
            Status = status,
            RetryCount = retryCount,
            LockedUntil = lockedUntil,
        };

    private static async Task EventuallyAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(200);
        }

        throw new Xunit.Sdk.XunitException("Condition was not satisfied before timeout.");
    }

    public sealed class Containers : IAsyncLifetime
    {
        private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithDatabase("manufacturingoutbox")
            .WithUsername("testuser")
            .WithPassword("testpass123!")
            .WithCleanUp(true)
            .Build();

        private readonly DotNet.Testcontainers.Containers.IContainer rabbit = new ContainerBuilder()
            .WithImage("rabbitmq:3-alpine")
            .WithPortBinding(5672, assignRandomHostPort: true)
            .WithEnvironment("RABBITMQ_DEFAULT_USER", "testuser")
            .WithEnvironment("RABBITMQ_DEFAULT_PASS", "testpass123!")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(5672))
            .WithCleanUp(true)
            .Build();

        private int rabbitPort;

        public async Task InitializeAsync()
        {
            await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync());
            rabbitPort = rabbit.GetMappedPublicPort(5672);
            await WaitForRabbitHandshakeAsync();
            await using var db = CreateDbContext();
            await db.Database.MigrateAsync();
        }

        public async Task DisposeAsync()
        {
            await rabbit.DisposeAsync();
            await postgres.DisposeAsync();
        }

        public ManufacturingDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ManufacturingDbContext>().UseNpgsql(postgres.GetConnectionString()).Options);

        public ConnectionFactory CreateRabbitConnectionFactory() => new()
        {
            HostName = "localhost",
            Port = rabbitPort,
            UserName = "testuser",
            Password = "testpass123!",
            RequestedConnectionTimeout = TimeSpan.FromSeconds(2),
        };

        /// <summary>Starts one dispatcher, as one replica would run it.</summary>
        public async Task<RunningDispatcher> StartDispatcherAsync(Dictionary<string, string?> overrides)
        {
            var settings = new Dictionary<string, string?>
            {
                ["EventBus:HostName"] = "localhost",
                ["EventBus:Port"] = rabbitPort.ToString(),
                ["EventBus:UserName"] = "testuser",
                ["EventBus:Password"] = "testpass123!",
                ["Outbox:PollIntervalMilliseconds"] = "100",
                ["Outbox:RetryBaseDelaySeconds"] = "0",
                ["Outbox:StatsIntervalSeconds"] = "1",
            };
            foreach (var (key, value) in overrides)
                settings[key] = value;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddDebug());
            services.AddSingleton<IManufacturingDbContextFactory>(new SingleDatabaseFactory(this));
            var provider = services.BuildServiceProvider();
            var dispatcher = new ManufacturingOutboxDispatcher(
                provider.GetRequiredService<IServiceScopeFactory>(),
                configuration,
                provider.GetRequiredService<ILogger<ManufacturingOutboxDispatcher>>());
            await dispatcher.StartAsync(CancellationToken.None);
            return new RunningDispatcher(dispatcher, provider);
        }

        private async Task WaitForRabbitHandshakeAsync()
        {
            Exception? lastError = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                try
                {
                    using var connection = CreateRabbitConnectionFactory().CreateConnection();
                    return;
                }
                catch (Exception error) when (error is SocketException or RabbitMQ.Client.Exceptions.BrokerUnreachableException)
                {
                    lastError = error;
                    await Task.Delay(500);
                }
            }

            throw new TimeoutException("RabbitMQ did not complete its AMQP handshake before the test fixture timeout.", lastError);
        }

        private sealed class SingleDatabaseFactory(Containers containers) : IManufacturingDbContextFactory
        {
            public ManufacturingDbContext CreateDbContext(string? tenantKey = null) => containers.CreateDbContext();

            public Task<ManufacturingDbContext> CreateDbContextAsync(string? tenantKey = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(containers.CreateDbContext());

            public ManufacturingDbContext CreateDbContextForConnection(string connectionName) => containers.CreateDbContext();

            public Task<ManufacturingDbContext> CreateDbContextForConnectionAsync(string connectionName, CancellationToken cancellationToken = default) =>
                Task.FromResult(containers.CreateDbContext());

            public IReadOnlyList<string> GetRegisteredConnectionNames() => ["ManufacturingDb"];
        }
    }

    public sealed class RunningDispatcher(ManufacturingOutboxDispatcher dispatcher, ServiceProvider provider) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await dispatcher.StopAsync(CancellationToken.None);
            dispatcher.Dispose();
            await provider.DisposeAsync();
        }
    }
}
