using System.Text;
using System.Text.Json;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Manufacturing;
using His.Hope.Contracts.Messaging;
using His.Hope.ManufacturingService.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

/// <summary>
/// ADR 019 P0: application-level tenant isolation must fail closed. A missing tenant is
/// rejected, another tenant's row looks exactly like a missing row, and writes are checked
/// against the current tenant before they reach the database.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class TenantIsolationTests : IAsyncLifetime
{
    private const string TenantA = "tenant-isolation-a";
    private const string TenantB = "tenant-isolation-b";

    private PostgreSqlContainer? container;
    private IDbContextFactory<ManufacturingDbContext> dbFactory = null!;
    private IDbContextFactory<ManufacturingDbContext> auditedDbFactory = null!;

    public async Task InitializeAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MANUFACTURING_TEST_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
        {
            container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("manufacturingtenantisolation")
                .WithUsername("testuser")
                .WithPassword("testpass123!")
                .WithCleanUp(true)
                .Build();
            await container.StartAsync();
            connection = container.GetConnectionString();
        }

        var options = new DbContextOptionsBuilder<ManufacturingDbContext>()
            .UseNpgsql(connection, npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name))
            .Options;
        dbFactory = new TestDbContextFactory(options);
        auditedDbFactory = new TestDbContextFactory(new DbContextOptionsBuilder<ManufacturingDbContext>(options)
            .AddInterceptors(new ManufacturingAuditSaveChangesInterceptor(new HttpContextAccessor()))
            .Options);
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (container is not null) await container.DisposeAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task List_queries_reject_a_missing_tenant_instead_of_returning_every_tenant(string? tenantKey)
    {
        var store = new PostgresManufacturingStore(dbFactory);

        await FluentActions.Awaiting(() => store.GetLotsAsync(tenantKey!, null, null, 50))
            .Should().ThrowAsync<ArgumentException>();
        FluentActions.Invoking(() => store.GetTransformationSummaries(tenantKey!, null, 50))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => store.GetRecipes(tenantKey!, null, null, 50))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => store.GetMachines(tenantKey!, null, 50))
            .Should().Throw<ArgumentException>();
        await FluentActions.Awaiting(() => store.GetQualityInspectionsAsync(Guid.NewGuid(), tenantKey!, 50))
            .Should().ThrowAsync<ArgumentException>();
        FluentActions.Invoking(() => store.LotExists(Guid.NewGuid(), tenantKey!))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task List_queries_return_only_the_requested_tenant()
    {
        var store = new PostgresManufacturingStore(dbFactory);
        var lotA = await store.CreateLotAsync(new CreateLotRequest(TenantA, "RM-ISO-LIST", 10, "kg"));
        var lotB = await store.CreateLotAsync(new CreateLotRequest(TenantB, "RM-ISO-LIST", 10, "kg"));
        await store.CreateMachineAsync(new CreateMachineRequest(TenantA, "M-ISO-LIST-A", "Machine A"));
        await store.CreateMachineAsync(new CreateMachineRequest(TenantB, "M-ISO-LIST-B", "Machine B"));

        var lots = await store.GetLotsAsync(TenantA, "RM-ISO-LIST", null, 50);
        lots.Should().ContainSingle().Which.Id.Should().Be(lotA.Id);
        store.GetMachines(TenantA, null, 50).Should().OnlyContain(x => x.TenantKey == TenantA)
            .And.Contain(x => x.Code == "M-ISO-LIST-A");
        store.LotExists(lotA.Id, TenantA).Should().BeTrue();
        store.LotExists(lotB.Id, TenantA).Should().BeFalse();
    }

    [Fact]
    public async Task Another_tenants_row_is_indistinguishable_from_a_missing_row()
    {
        var store = new PostgresManufacturingStore(dbFactory);
        var foreignLot = await store.CreateLotAsync(new CreateLotRequest(TenantB, "RM-ISO-FOREIGN", 25, "kg", "Quarantined"));
        var foreignMachine = await store.CreateMachineAsync(new CreateMachineRequest(TenantB, "M-ISO-FOREIGN", "Foreign machine"));

        var missingDisposition = await store.SetLotDispositionAsync(Guid.NewGuid(), "Released", TenantA, "qa");
        var foreignDisposition = await store.SetLotDispositionAsync(foreignLot.Id, "Released", TenantA, "qa");
        foreignDisposition.Should().Be(missingDisposition);
        foreignDisposition.Error.Should().Be(ManufacturingErrorCodes.LotNotFound);

        var calibration = new CreateMachineCalibrationRequest("Temperature", "CAL-ISO-001", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var missingCalibration = store.CreateMachineCalibration(Guid.NewGuid(), calibration, TenantA);
        var foreignCalibration = store.CreateMachineCalibration(foreignMachine.Id, calibration, TenantA);
        foreignCalibration.Should().Be(missingCalibration);
        foreignCalibration.Error.Should().Be(ManufacturingErrorCodes.MachineNotFound);

        var transformation = await store.CreateTransformationAsync(new CreateTransformationRequest(
            TenantA, "WIP-ISO", 1, "kg", [new TransformationInput(foreignLot.Id, 1)]));
        transformation.Error.Should().Be("input_lot_not_found");

        await using var verify = await dbFactory.CreateDbContextAsync();
        var persisted = await verify.Lots.AsNoTracking().SingleAsync(x => x.Id == foreignLot.Id);
        persisted.Disposition.Should().Be("Quarantined");
        persisted.Quantity.Should().Be(25);
    }

    [Fact]
    public async Task Save_rejects_a_tenant_scoped_row_without_a_tenant_key()
    {
        await using var db = await auditedDbFactory.CreateDbContextAsync();
        db.Lots.Add(new ManufacturingLotEntity
        {
            Id = Guid.NewGuid(), TenantKey = " ", Sku = "RM-ISO-EMPTY", Quantity = 1, Uom = "kg",
            Disposition = "Released", LotCode = $"LOT-ISO-{Guid.NewGuid():N}", LotType = "Unspecified",
            QualityStatus = "Passed", CreatedBy = "test", CreatedAt = DateTimeOffset.UtcNow
        });

        await FluentActions.Awaiting(() => db.SaveChangesAsync())
            .Should().ThrowAsync<ManufacturingTenantIntegrityException>()
            .WithMessage("tenant_key_required*");
    }

    [Fact]
    public async Task Save_rejects_a_row_for_another_tenant_than_the_current_tenant_scope()
    {
        var store = new PostgresManufacturingStore(auditedDbFactory);

        using (HisHopeTenantScope.Begin(TenantA))
        {
            await FluentActions.Awaiting(() => store.CreateLotAsync(new CreateLotRequest(TenantB, "RM-ISO-SCOPE", 1, "kg")))
                .Should().ThrowAsync<ManufacturingTenantIntegrityException>()
                .WithMessage("tenant_key_mismatch*");

            var own = await store.CreateLotAsync(new CreateLotRequest(TenantA, "RM-ISO-SCOPE", 1, "kg"));
            own.TenantKey.Should().Be(TenantA);
        }

        await using var verify = await dbFactory.CreateDbContextAsync();
        (await verify.Lots.AnyAsync(x => x.TenantKey == TenantB && x.Sku == "RM-ISO-SCOPE")).Should().BeFalse();
        (await verify.AuditEvents.AnyAsync(x => x.TenantKey == TenantA && x.EntityType == nameof(ManufacturingLotEntity))).Should().BeTrue();
    }

    [Fact]
    public async Task Save_without_a_current_tenant_allows_background_work_for_any_tenant()
    {
        HisHopeTenantScope.Current.Should().BeNull();
        var store = new PostgresManufacturingStore(auditedDbFactory);

        var lotA = await store.CreateLotAsync(new CreateLotRequest(TenantA, "RM-ISO-BACKGROUND", 1, "kg"));
        var lotB = await store.CreateLotAsync(new CreateLotRequest(TenantB, "RM-ISO-BACKGROUND", 1, "kg"));

        lotA.TenantKey.Should().Be(TenantA);
        lotB.TenantKey.Should().Be(TenantB);
    }

    private sealed class TestDbContextFactory(DbContextOptions<ManufacturingDbContext> options) : IDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext() => new(options);
        public Task<ManufacturingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ManufacturingDbContext(options));
    }
}

public sealed class ManufacturingAnalyticsEnvelopeTenantTests
{
    private static JsonElement Payload(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Tenant_comes_from_the_transport_envelope()
    {
        var headers = new Dictionary<string, object> { [IntegrationEventTransportHeaders.TenantKey] = Encoding.UTF8.GetBytes("tenant-a") };

        ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, Payload("""{"tenantKey":"tenant-a"}"""))
            .Should().Be("tenant-a");
        ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, Payload("""{"lotId":"x"}"""))
            .Should().Be("tenant-a");
    }

    [Fact]
    public void Message_without_envelope_tenant_is_rejected_even_when_the_payload_names_one()
    {
        var headers = new Dictionary<string, object> { [IntegrationEventTransportHeaders.EventType] = "Manufacturing.LotReleased.v1" };

        FluentActions.Invoking(() => ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, Payload("""{"tenantKey":"tenant-a"}""")))
            .Should().Throw<ManufacturingEventValidationException>().WithMessage("event_missing_tenant");
        FluentActions.Invoking(() => ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(null, Payload("{}")))
            .Should().Throw<ManufacturingEventValidationException>().WithMessage("event_missing_tenant");
    }

    [Fact]
    public void Payload_tenant_that_disagrees_with_the_envelope_is_rejected()
    {
        var headers = new Dictionary<string, object> { [IntegrationEventTransportHeaders.TenantKey] = "tenant-a" };

        FluentActions.Invoking(() => ManufacturingAnalyticsConsumer.ResolveEnvelopeTenant(headers, Payload("""{"tenantKey":"tenant-b"}""")))
            .Should().Throw<ManufacturingEventValidationException>().WithMessage("event_tenant_mismatch");
    }
}
