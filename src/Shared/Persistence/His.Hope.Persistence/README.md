# His.Hope.Persistence

Use `AddHisHopeMigrationRunner<TDbContext>()` in a dedicated deployment worker or migration job. Web hosts should keep `Persistence:RunMigrationsOnStartup=false`; migrations are explicit and observable rather than hidden in request-serving startup.

## Shared database performance policy

Register `AddHisHopeDatabasePerformance(configuration)` once in each service and configure its DbContext with the service-provider overload of `UseHisHopeNpgsql`. The policy centralizes connection pool limits, command and connection timeouts, transient retry, batch size, safe EF diagnostics, and slow-command telemetry. Slow-command logs contain duration, command type, and parameter count only; SQL text and parameter values are intentionally excluded.

Tenant-aware PostgreSQL services should use `AddHisHopeTenantAwareNpgsqlDbContextFactory<TContext>`; it composes tenant connection resolution with the shared database policy and leaves only provider migrations configuration and service-specific EF interceptors to the caller. The lower-level factory remains available for non-PostgreSQL or exceptional adapters.

Production defaults remain tracking-safe (`TrackAll` unless explicitly configured), disable sensitive-data logging, and use a 500 ms slow-command threshold. Services still own their DbContext model, query shape, indexes, migrations, and tenant isolation.

Supported configuration keys under `Database` include `ConnectionTimeoutSeconds`, `CommandTimeoutSeconds`, `KeepAliveSeconds`, `MinPoolSize`, `MaxPoolSize`, `ConnectionLifetimeSeconds`, `ConnectionIdleLifetimeSeconds`, `MaxRetryCount`, `MaxRetryDelaySeconds`, `MaxBatchSize`, `DefaultQueryTrackingBehavior`, `EnableDetailedErrors`, `EnableSensitiveDataLogging`, and `SlowQueryThresholdMilliseconds`.

## Tenant row-level security (ADR 019)

`Tenancy/Rls` holds the second tenant barrier for shared-tier PostgreSQL databases:

- `AddHisHopeTenantRls(configuration)` binds `TenantRls` and registers `TenantKeyConnectionInterceptor`; `optionsBuilder.UseHisHopeTenantRls(serviceProvider)` adds it only when `TenantRls:Enabled=true`. On every EF connection open it runs `SELECT set_config('app.tenant_key', @tenant_key, false)` with `HisHopeTenantScope.Current` (empty, which fails closed, when no tenant is in scope). Background jobs and consumers must wrap tenant work in `HisHopeTenantScope.Begin(tenant)`.
- Connection strings with `No Reset On Close=true` are refused at registration and at open: the pool must reset session state so a tenant value never reaches the next pool user.
- Migrations: `migrationBuilder.EnableTenantRls(table, tenantColumn)` (policies `tenant_isolation` and, when `<db>_cross_tenant` exists, read-only `tenant_cross_read`; `TenantRlsEnforcement.PoliciesOnly` leaves ENABLE/FORCE to the runtime switch), `DisableTenantRls(table)`, and `WithTenantRlsSuspended(tables, sql)` for cross-tenant data migrations (the owner lifts FORCE for the migration transaction only; there is no BYPASSRLS role).
- Model: `entity.IsTenantGlobal(reason)` declares a global table; every other table with a `TenantKey` property is tenant-scoped (`model.GetTenantScopedTables()`).
- `TenantRlsStateApplier.ApplyAsync(db, enforce, crossTenantRole)` makes ENABLE/FORCE on every tenant-scoped table match `TenantRls:Enforce` (defaults to `Enabled`). Run it from the migration path; it alters only tables whose state differs and refuses to enforce a table without its policy.
- `scripts/ci/check-tenant-rls.ps1` reports tables with `tenant_key` but no policy and tables without `tenant_key` that are not declared global (`-Strict` to fail).
