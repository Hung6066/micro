using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Configuration;
using His.Hope.Infrastructure.DataLifecycle;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using His.Hope.Persistence;
using His.Hope.Infrastructure.Saga;
using His.Hope.ManufacturingService.Infrastructure.Saga;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

public static class ManufacturingInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddManufacturingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<SoftDeleteInterceptor>();
        services.AddSingleton<ManufacturingAuditSaveChangesInterceptor>();
        services.AddSingleton<ManufacturingConcurrencySaveChangesInterceptor>();
        // ADR 019 P1: TenantRls:Enabled adds the app.tenant_key connection interceptor; when it
        // is false (default) UseHisHopeTenantRls is a no-op and nothing changes at runtime.
        services.AddHisHopeTenantRls(configuration);
        services.AddHisHopeTenantAwareNpgsqlDbContextFactory<ManufacturingDbContext>(
            "manufacturing",
            configuration,
            npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name),
            (sp, builder) => builder
                .AddInterceptors(
                    sp.GetRequiredService<SoftDeleteInterceptor>(),
                    sp.GetRequiredService<ManufacturingConcurrencySaveChangesInterceptor>(),
                    sp.GetRequiredService<ManufacturingAuditSaveChangesInterceptor>())
                .UseHisHopeTenantRls(sp));
        // ADR 019: read-only cross-tenant login for fan-out discovery (TenantRls:CrossTenantVaultRole,
        // or the static TenantRls:CrossTenantConnectionName); never used for tenant work.
        services.AddHisHopeTenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>(
            "manufacturing",
            npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name));
        services.AddSingleton<IManufacturingDbContextFactory>(sp =>
            new ManufacturingDbContextFactoryBridge(sp.GetRequiredService<IHisHopeDbContextFactory<ManufacturingDbContext>>()));
        services.AddSingleton<PostgresManufacturingStore>();
        services.AddSingleton<ManufacturingMobileOperationReplayStore>();
        services.AddSingleton<ManufacturingRowVersionStore>();
        services.AddSingleton<IManufacturingProductionStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingCapaStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingMaintenanceStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingDashboardStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<ManufacturingTraceabilityReadStore>();
        services.AddSingleton<IManufacturingTraceabilityReadRepository>(sp => sp.GetRequiredService<ManufacturingTraceabilityReadStore>());
        services.AddSingleton<ManufacturingRecallStore>();
        services.AddSingleton<ManufacturingLotShipmentStore>();
        services.AddSingleton<IManufacturingRecallStore>(sp => sp.GetRequiredService<ManufacturingRecallStore>());
        services.AddSingleton<IManufacturingQualityWorkflowStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingRecipeWorkflowStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingComplianceStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingPlanningWorkflowStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<IManufacturingListStore>(sp => sp.GetRequiredService<PostgresManufacturingStore>());
        services.AddSingleton<ManufacturingIntegrationStore>();
        services.AddSingleton<IManufacturingIntegrationStore>(sp => sp.GetRequiredService<ManufacturingIntegrationStore>());
        services.AddSingleton<IManufacturingAuditTrailStore, ManufacturingAuditTrailStore>();
        services.AddSingleton<ManufacturingCrossEntityWorkflowStore>();
        services.AddSingleton<IManufacturingWorkflowStore>(sp => sp.GetRequiredService<ManufacturingCrossEntityWorkflowStore>());
        services.AddSingleton<ManufacturingProcurementStore>();
        services.AddSingleton<IManufacturingProcurementStore>(sp => sp.GetRequiredService<ManufacturingProcurementStore>());
        services.AddSingleton<ManufacturingMasterDataStore>();
        services.AddSingleton<IManufacturingMasterDataStore>(sp => sp.GetRequiredService<ManufacturingMasterDataStore>());
        services.AddSingleton<IManufacturingCodeStore, ManufacturingCodeStore>();
        services.AddSingleton<ManufacturingReservationStore>();
        services.AddSingleton<IManufacturingReservationStore>(sp => sp.GetRequiredService<ManufacturingReservationStore>());
        services.AddSagaOptions(configuration);
        services.AddSagaPersistence((sp, options) =>
            options.UseHisHopeNpgsql(
                sp,
                configuration,
                "ManufacturingDb",
                npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name)));
        services.AddSingleton<ISagaStep<CommerceOrderFulfillmentSagaData>, CommerceOrderFulfillmentSagaStep>();
        services.AddSagaOrchestrator<CommerceOrderFulfillmentSagaData>();
        services.AddSagaRecoveryHandler<CommerceOrderFulfillmentSagaData>();
        services.AddSagaRecoveryService();
        services.AddSingleton<ManufacturingProductionStore>();
        services.AddSingleton<IManufacturingProductionOrderStore>(sp => sp.GetRequiredService<ManufacturingProductionStore>());
        services.AddSingleton<ManufacturingMlDataStore>();
        services.AddSingleton<IManufacturingMlDataStore>(sp => sp.GetRequiredService<ManufacturingMlDataStore>());
        services.AddSingleton<ManufacturingLifecycleAutomation>();
        services.AddHostedService<ManufacturingAnalyticsConsumer>();
        services.AddHostedService<CommerceOrderConsumer>();
        services.AddHostedService<ManufacturingOutboxDispatcher>();
        services.AddHostedService<ManufacturingLifecycleAutomationWorker>();
        services.AddSingleton<ManufacturingRetentionPurge>();
        services.AddHostedService<ManufacturingRetentionWorker>();

        return services;
    }

    public static async Task MigrateManufacturingDatabaseAsync(
        this IServiceProvider services,
        bool initializeApplicationStores = true,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IManufacturingDbContextFactory>();
        var logger = services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("His.Hope.ManufacturingService.DatabaseMigrations");
        var tenantRls = scope.ServiceProvider.GetRequiredService<IOptions<TenantRlsOptions>>().Value;
        tenantRls.Validate();
        foreach (var connectionName in dbFactory.GetRegisteredConnectionNames())
        {
            await using var db = dbFactory.CreateDbContextForConnection(connectionName);
            await MigrateWithAdvisoryLockAsync(
                db,
                "His.Hope.ManufacturingService.Migrations",
                "ManufacturingService",
                connectionName,
                logger,
                cancellationToken,
                // ADR 019 P1 RLS switch: the migration only creates the policies; this step makes
                // ENABLE/FORCE on every tenant-scoped table match TenantRls:Enforce (default:
                // TenantRls:Enabled). It runs under the migration advisory lock as the table
                // owner, alters only tables whose state differs, and turns RLS off again when
                // the flag is false, so a deployment without the interceptor is never locked out.
                (migratedDb, ct) => TenantRlsStateApplier.ApplyAsync(
                    migratedDb,
                    tenantRls.EnforceEffective,
                    tenantRls.CrossTenantRole,
                    logger,
                    ct));
        }

        await using var sagaDb = await scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<SagaDbContext>>()
            .CreateDbContextAsync(cancellationToken);
        await MigrateWithAdvisoryLockAsync(
            sagaDb,
            "His.Hope.ManufacturingService.Saga.Migrations",
            "ManufacturingSaga",
            "ManufacturingDb",
            logger,
            cancellationToken);

        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        if (!initializeApplicationStores || !configuration.GetValue<bool>("Manufacturing:SeedDemoData"))
            return;

        // Demo seeding writes tenant rows; under enforced RLS each seed runs inside the scope of
        // the tenant it writes (startup has no request tenant).
        using (tenantRls.EnforceEffective ? HisHopeTenantScope.Begin(PostgresManufacturingStore.LegacySeedTenantKey) : null)
            scope.ServiceProvider.GetRequiredService<PostgresManufacturingStore>().Initialize();
        using (HisHopeTenantScope.Begin(ManufacturingDemoSeeder.TenantKey))
            ManufacturingDemoSeeder.Seed(scope.ServiceProvider.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>());
    }

    private static async Task MigrateWithAdvisoryLockAsync(
        DbContext db,
        string lockNamespace,
        string schemaOwner,
        string connectionName,
        ILogger logger,
        CancellationToken cancellationToken,
        Func<DbContext, CancellationToken, Task>? afterMigrate = null)
    {
        var elapsed = Stopwatch.StartNew();
        var phase = "open_connection";
        var connectionOpened = false;
        var lockAcquired = false;
        logger.LogInformation(
            "Manufacturing database migration started for {SchemaOwner} connection {ConnectionName}",
            schemaOwner,
            connectionName);
        try
        {
            logger.LogInformation(
                "Manufacturing database migration phase started: {Phase} for {SchemaOwner} connection {ConnectionName}",
                phase,
                schemaOwner,
                connectionName);
            elapsed.Restart();
            await db.Database.OpenConnectionAsync(cancellationToken);
            connectionOpened = true;
            logger.LogInformation(
                "Manufacturing database migration phase completed: {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms",
                phase,
                schemaOwner,
                connectionName,
                elapsed.ElapsedMilliseconds);

            phase = "acquire_advisory_lock";
            logger.LogInformation(
                "Manufacturing database migration phase started: {Phase} for {SchemaOwner} connection {ConnectionName}",
                phase,
                schemaOwner,
                connectionName);
            elapsed.Restart();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_lock(hashtext({lockNamespace}), hashtext({connectionName}))",
                cancellationToken);
            lockAcquired = true;
            logger.LogInformation(
                "Manufacturing database migration phase completed: {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms",
                phase,
                schemaOwner,
                connectionName,
                elapsed.ElapsedMilliseconds);

            phase = "apply_migrations";
            logger.LogInformation(
                "Manufacturing database migration phase started: {Phase} for {SchemaOwner} connection {ConnectionName}",
                phase,
                schemaOwner,
                connectionName);
            elapsed.Restart();
            await db.Database.MigrateAsync(cancellationToken);
            logger.LogInformation(
                "Manufacturing database migration phase completed: {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms",
                phase,
                schemaOwner,
                connectionName,
                elapsed.ElapsedMilliseconds);

            phase = "verify_schema";
            logger.LogInformation(
                "Manufacturing database migration phase started: {Phase} for {SchemaOwner} connection {ConnectionName}",
                phase,
                schemaOwner,
                connectionName);
            elapsed.Restart();
            MigrationSchemaVerifier.Verify(db, schemaOwner);
            logger.LogInformation(
                "Manufacturing database migration phase completed: {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms",
                phase,
                schemaOwner,
                connectionName,
                elapsed.ElapsedMilliseconds);

            if (afterMigrate is not null)
            {
                phase = "apply_tenant_rls_state";
                elapsed.Restart();
                await afterMigrate(db, cancellationToken);
                logger.LogInformation(
                    "Manufacturing database migration phase completed: {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms",
                    phase,
                    schemaOwner,
                    connectionName,
                    elapsed.ElapsedMilliseconds);
            }

            logger.LogInformation(
                "Manufacturing database migration completed for {SchemaOwner} connection {ConnectionName}",
                schemaOwner,
                connectionName);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Manufacturing database migration failed in phase {Phase} for {SchemaOwner} connection {ConnectionName} after {ElapsedMilliseconds} ms; exception type {ExceptionType}, HRESULT {HResult}",
                phase,
                schemaOwner,
                connectionName,
                elapsed.ElapsedMilliseconds,
                exception.GetType().Name,
                exception.HResult);
            throw;
        }
        finally
        {
            try
            {
                if (lockAcquired)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_unlock(hashtext({lockNamespace}), hashtext({connectionName}))",
                        CancellationToken.None);
                }
            }
            finally
            {
                if (connectionOpened)
                    await db.Database.CloseConnectionAsync();
            }
        }
    }
}
