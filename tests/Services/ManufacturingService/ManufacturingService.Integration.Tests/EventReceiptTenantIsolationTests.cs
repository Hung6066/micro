using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;
using Xunit;

/// <summary>
/// manufacturing_event_receipts is a tenant-global table (no RLS), so the receipts read model
/// must filter on tenant_key itself: a tenant never sees another tenant's receipts, and rows that
/// could not be attributed (tenant_key NULL) are never returned.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class EventReceiptTenantIsolationTests : IAsyncLifetime
{
    private const string TenantA = "receipts-tenant-a";
    private const string TenantB = "receipts-tenant-b";
    private const string MigrationBeforeTenantKey = "20261202070950_AddTenantRlsPolicies";

    private PostgreSqlContainer? container;
    private IDbContextFactory<ManufacturingDbContext> dbFactory = null!;

    public async Task InitializeAsync()
    {
        container = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithDatabase("manufacturingeventreceipts")
            .WithUsername("testuser")
            .WithPassword("testpass123!")
            .WithCleanUp(true)
            .Build();
        await container.StartAsync();

        var options = new DbContextOptionsBuilder<ManufacturingDbContext>()
            .UseNpgsql(container.GetConnectionString(), npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name))
            .Options;
        dbFactory = new TestDbContextFactory(options);
    }

    public async Task DisposeAsync()
    {
        if (container is not null) await container.DisposeAsync();
    }

    [Fact]
    public async Task A_tenant_sees_only_its_own_receipts_and_never_unattributed_ones()
    {
        await MigrateAsync();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.EventReceipts.AddRange(
                Receipt(TenantA, "Manufacturing.LotCreated.v1", "lot-a"),
                Receipt(TenantB, "Manufacturing.LotCreated.v1", "lot-b"),
                Receipt(TenantB, "Manufacturing.InspectionCompleted.v1", "inspection-b"),
                Receipt(null, "Manufacturing.LotCreated.v1", "lot-unattributed"));
            await db.SaveChangesAsync();
        }

        var store = new ManufacturingIntegrationStore(dbFactory);

        store.GetEventReceipts(TenantA, null, 100).Select(x => x.AggregateId)
            .Should().BeEquivalentTo(["lot-a"]);
        store.GetEventReceipts(TenantB, null, 100).Select(x => x.AggregateId)
            .Should().BeEquivalentTo(["lot-b", "inspection-b"]);
        store.GetEventReceipts(TenantA, "Manufacturing.InspectionCompleted.v1", 100)
            .Should().BeEmpty("the event type filter must not widen the tenant filter");
        store.GetEventReceipts("receipts-tenant-c", null, 100).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_missing_tenant_returns_nothing_instead_of_unattributed_rows(string tenantKey)
    {
        await MigrateAsync();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.EventReceipts.Add(Receipt(null, "Manufacturing.LotCreated.v1", "lot-unattributed"));
            await db.SaveChangesAsync();
        }

        new ManufacturingIntegrationStore(dbFactory).GetEventReceipts(tenantKey, null, 100).Should().BeEmpty();
    }

    [Fact]
    public async Task Migration_backfills_the_tenant_from_the_payload_and_tolerates_invalid_json()
    {
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeTenantKey);
            // ExecuteSqlRaw formats the SQL, so the JSON braces are doubled.
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO manufacturing_event_receipts (id, event_type, aggregate_id, content, received_at) VALUES
                (gen_random_uuid(), 'Manufacturing.LotCreated.v1', 'camel', '{{"eventId":"x","tenantKey":"receipts-tenant-a"}}', now()),
                (gen_random_uuid(), 'Commerce.OrderPlaced.v1', 'pascal', '{{"EventId":"x","TenantKey":"receipts-tenant-b"}}', now()),
                (gen_random_uuid(), 'Manufacturing.LotCreated.v1', 'truncated', '{{"tenantKey":"receipts-tenant-a"', now()),
                (gen_random_uuid(), 'Manufacturing.LotCreated.v1', 'not-json', 'plain text', now()),
                (gen_random_uuid(), 'Manufacturing.LotCreated.v1', 'no-tenant', '{{"eventId":"x"}}', now()),
                (gen_random_uuid(), 'Manufacturing.LotCreated.v1', 'blank-tenant', '{{"tenantKey":"  "}}', now())
                """);
        }

        await MigrateAsync();

        await using var verify = await dbFactory.CreateDbContextAsync();
        var tenants = await verify.EventReceipts.AsNoTracking()
            .ToDictionaryAsync(x => x.AggregateId, x => x.TenantKey);
        tenants.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["camel"] = TenantA,
            ["pascal"] = TenantB,
            ["truncated"] = null,
            ["not-json"] = null,
            ["no-tenant"] = null,
            ["blank-tenant"] = null,
        });

        var store = new ManufacturingIntegrationStore(dbFactory);
        store.GetEventReceipts(TenantA, null, 100).Select(x => x.AggregateId).Should().BeEquivalentTo(["camel"]);
        store.GetEventReceipts(TenantB, null, 100).Select(x => x.AggregateId).Should().BeEquivalentTo(["pascal"]);
    }

    private async Task MigrateAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }

    private static ManufacturingEventReceiptEntity Receipt(string? tenantKey, string eventType, string aggregateId) => new()
    {
        Id = Guid.NewGuid(),
        TenantKey = tenantKey,
        EventType = eventType,
        AggregateId = aggregateId,
        Content = "{}",
        ReceivedAt = DateTime.UtcNow,
    };

    private sealed class TestDbContextFactory(DbContextOptions<ManufacturingDbContext> options) : IDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext() => new(options);
        public Task<ManufacturingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ManufacturingDbContext(options));
    }
}
