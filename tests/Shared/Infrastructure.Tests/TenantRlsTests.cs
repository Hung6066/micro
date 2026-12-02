using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace His.Hope.Infrastructure.Tests;

public sealed class TenantKeyConnectionInterceptorTests
{
    [Fact]
    public void Opened_connection_sets_the_current_tenant_with_a_parameterized_set_config()
    {
        var connection = new RecordingConnection();
        var interceptor = new TenantKeyConnectionInterceptor(() => "  tenant-a ");

        interceptor.ConnectionOpened(connection, null!);

        var command = connection.Executed.Should().ContainSingle().Subject;
        command.CommandText.Should().Be("SELECT set_config('app.tenant_key', @tenant_key, false)");
        command.Parameters.Count.Should().Be(1);
        command.Parameters[0].ParameterName.Should().Be("tenant_key");
        command.Parameters[0].Value.Should().Be("tenant-a");
        command.CommandText.Should().NotContain("tenant-a", "the tenant must never be concatenated into SQL");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Without_a_tenant_it_sets_an_empty_value_which_fails_closed(string? tenant)
    {
        var connection = new RecordingConnection();
        var interceptor = new TenantKeyConnectionInterceptor(() => tenant);

        await interceptor.ConnectionOpenedAsync(connection, null!);

        connection.Executed.Should().ContainSingle()
            .Which.Parameters[0].Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task Default_interceptor_reads_the_ambient_tenant_scope_used_by_background_jobs()
    {
        var interceptor = new TenantKeyConnectionInterceptor();
        interceptor.ResolveTenantKey().Should().BeEmpty();

        using (HisHopeTenantScope.Begin("tenant-job"))
        {
            var connection = new RecordingConnection();
            await Task.Run(() => interceptor.ConnectionOpenedAsync(connection, null!));
            connection.Executed.Single().Parameters[0].Value.Should().Be("tenant-job");

            using (HisHopeTenantScope.Begin("tenant-nested"))
                interceptor.ResolveTenantKey().Should().Be("tenant-nested");
            interceptor.ResolveTenantKey().Should().Be("tenant-job");
        }

        interceptor.ResolveTenantKey().Should().BeEmpty();
    }

    [Fact]
    public void Refuses_to_open_on_a_pool_that_does_not_reset_session_state()
    {
        var connection = new RecordingConnection
        {
            ConnectionString = "Host=db;Database=app;Username=u;No Reset On Close=true"
        };
        var interceptor = new TenantKeyConnectionInterceptor(() => "tenant-a");

        FluentActions.Invoking(() => interceptor.ConnectionOpened(connection, null!))
            .Should().Throw<InvalidOperationException>().WithMessage("*No Reset On Close*");
        connection.Executed.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Host=db;Database=app;Username=u;No Reset On Close=true", true)]
    [InlineData("Host=db;Database=app;Username=u;NoResetOnClose=True", true)]
    [InlineData("Host=db;Database=app;Username=u;No Reset On Close=false", false)]
    [InlineData("Host=db;Database=app;Username=u", false)]
    [InlineData(null, false)]
    public void Connection_guard_rejects_only_disabled_pool_reset(string? connectionString, bool rejected)
    {
        var act = () => TenantRlsConnectionGuard.EnsurePoolResetsSessionState(connectionString);

        if (rejected)
            act.Should().Throw<InvalidOperationException>();
        else
            act.Should().NotThrow();
    }

    [Fact]
    public void Registration_refuses_a_no_reset_connection_string_at_startup()
    {
        var builder = new DbContextOptionsBuilder()
            .UseNpgsql("Host=db;Database=app;Username=u;Password=p;No Reset On Close=true");

        FluentActions.Invoking(() => builder.UseHisHopeTenantRls(new TenantKeyConnectionInterceptor()))
            .Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("Host=db;Database=app;Username=u;Password=p", 65536)]
    [InlineData("Host=db;Database=app;Username=u;Password=p;Write Buffer Size=8192", 65536)]
    [InlineData("Host=db;Database=app;Username=u;Password=p;Write Buffer Size=131072", 131072)]
    public void Registration_raises_the_write_buffer_to_at_least_64_KiB(string connectionString, int expected)
    {
        var builder = new DbContextOptionsBuilder().UseNpgsql(connectionString);

        builder.UseHisHopeTenantRls(new TenantKeyConnectionInterceptor(() => "tenant-a"));

        var relational = builder.Options.Extensions.OfType<RelationalOptionsExtension>().Should().ContainSingle().Subject;
        var tuned = new Npgsql.NpgsqlConnectionStringBuilder(relational.ConnectionString);
        tuned.WriteBufferSize.Should().Be(expected);
        tuned.Password.Should().Be("p");
        tuned.Host.Should().Be("db");
    }

    [Fact]
    public void Without_RLS_the_connection_string_is_left_alone()
    {
        var configuration = new ConfigurationBuilder().Build();
        using var provider = new ServiceCollection().AddHisHopeTenantRls(configuration).BuildServiceProvider();
        var builder = new DbContextOptionsBuilder().UseNpgsql("Host=db;Database=app;Username=u;Password=p");

        builder.UseHisHopeTenantRls(provider);

        builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString
            .Should().Be("Host=db;Database=app;Username=u;Password=p");
    }

    [Fact]
    public void Opening_raises_the_write_buffer_of_a_string_replaced_at_open_time()
    {
        var connection = new RecordingConnection
        {
            StateValue = ConnectionState.Closed,
            ConnectionString = "Host=db;Database=app;Username=u;Password=fresh-vault-secret",
        };
        var interceptor = new TenantKeyConnectionInterceptor(() => "tenant-a");

        interceptor.ConnectionOpening(connection, null!, default);

        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connection.ConnectionString);
        builder.WriteBufferSize.Should().Be(TenantKeyConnectionInterceptor.MinimumWriteBufferSize);
        builder.Password.Should().Be("fresh-vault-secret");

        var assignments = connection.ConnectionStringAssignments;
        interceptor.ConnectionOpening(connection, null!, default);
        connection.ConnectionStringAssignments.Should().Be(assignments, "an already tuned string is never reassigned");
    }

    [Fact]
    public void Write_buffer_helper_returns_the_same_instance_when_nothing_changes()
    {
        const string large = "Host=db;Write Buffer Size=65536";
        TenantRlsConnectionGuard.WithMinimumWriteBufferSize(large).Should().BeSameAs(large);
        TenantRlsConnectionGuard.WithMinimumWriteBufferSize("not a connection string").Should().Be("not a connection string");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Opt_in_registration_follows_TenantRls_Enabled(bool enabled, bool interceptorAdded)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TenantRls:Enabled"] = enabled.ToString() })
            .Build();
        using var provider = new ServiceCollection().AddHisHopeTenantRls(configuration).BuildServiceProvider();
        var builder = new DbContextOptionsBuilder().UseNpgsql("Host=db;Database=app;Username=u;Password=p");

        builder.UseHisHopeTenantRls(provider);

        var interceptors = builder.Options.FindExtension<CoreOptionsExtension>()?.Interceptors ?? [];
        interceptors.OfType<TenantKeyConnectionInterceptor>().Any().Should().Be(interceptorAdded);
    }

    [Fact]
    public void Options_reject_enforcement_without_the_interceptor()
    {
        new TenantRlsOptions().EnforceEffective.Should().BeFalse();
        new TenantRlsOptions { Enabled = true }.EnforceEffective.Should().BeTrue();
        new TenantRlsOptions { Enabled = true, Enforce = false }.EnforceEffective.Should().BeFalse();
        FluentActions.Invoking(() => new TenantRlsOptions { Enforce = true }.Validate())
            .Should().Throw<InvalidOperationException>();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TenantRls:Enforce"] = "true" })
            .Build();
        using var provider = new ServiceCollection().AddHisHopeTenantRls(configuration).BuildServiceProvider();
        FluentActions.Invoking(() => provider.GetRequiredService<IOptions<TenantRlsOptions>>().Value)
            .Should().Throw<OptionsValidationException>();
    }

    private sealed class RecordingConnection : DbConnection
    {
        public List<RecordingCommand> Executed { get; } = [];

        private string _connectionString = "Host=db;Database=app;Username=u";

        public int ConnectionStringAssignments { get; private set; }

        [AllowNull]
        public override string ConnectionString
        {
            get => _connectionString;
            set
            {
                _connectionString = value ?? string.Empty;
                ConnectionStringAssignments++;
            }
        }

        public override string Database => "app";
        public override string DataSource => "db";
        public override string ServerVersion => "16";
        public ConnectionState StateValue { get; set; } = ConnectionState.Open;
        public override ConnectionState State => StateValue;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new RecordingCommand(this);
    }

    private sealed class RecordingCommand(RecordingConnection owner) : DbCommand
    {
        private readonly RecordingParameters _parameters = new();

        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery()
        {
            owner.Executed.Add(this);
            return 1;
        }
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new RecordingParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    private sealed class RecordingParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        [AllowNull]
        public override string ParameterName { get; set; } = string.Empty;
        public override int Size { get; set; }
        [AllowNull]
        public override string SourceColumn { get; set; } = string.Empty;
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class RecordingParameters : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => _items;
        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (var value in values) Add(value!); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => _items.Any(x => x.ParameterName == value);
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(x => x.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }
}

public sealed class TenantRlsSqlTests
{
    private const string Predicate = "\"tenant_key\" = NULLIF(current_setting('app.tenant_key', true), '')";

    [Fact]
    public void Enable_emits_force_and_an_idempotent_fail_closed_policy()
    {
        var sql = TenantRlsSql.EnableTenantRls("manufacturing_lots");

        sql.Should().Contain("ALTER TABLE \"manufacturing_lots\" ENABLE ROW LEVEL SECURITY;");
        sql.Should().Contain("ALTER TABLE \"manufacturing_lots\" FORCE ROW LEVEL SECURITY;");
        sql.Should().Contain("DROP POLICY IF EXISTS tenant_isolation ON \"manufacturing_lots\";");
        sql.Should().Contain("CREATE POLICY tenant_isolation ON \"manufacturing_lots\" AS PERMISSIVE FOR ALL");
        sql.Should().Contain($"USING ({Predicate})");
        sql.Should().Contain($"WITH CHECK ({Predicate})");
        sql.IndexOf("DROP POLICY IF EXISTS tenant_isolation", StringComparison.Ordinal)
            .Should().BeLessThan(sql.IndexOf("CREATE POLICY tenant_isolation", StringComparison.Ordinal));
    }

    [Fact]
    public void Cross_tenant_read_policy_is_select_only_and_guarded_by_role_existence()
    {
        var sql = TenantRlsSql.EnableTenantRls("manufacturing_lots");

        sql.Should().Contain("DROP POLICY IF EXISTS tenant_cross_read ON \"manufacturing_lots\";");
        sql.Should().Contain("cross_role text := current_database() || '_cross_tenant';");
        sql.Should().Contain("IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = cross_role)");
        sql.Should().Contain("CREATE POLICY tenant_cross_read ON %I.%I AS PERMISSIVE FOR SELECT TO %I USING (true)");
        sql.Should().NotContain("FOR ALL TO %I");

        TenantRlsSql.EnableTenantRls("t", crossTenantRole: "osdb_x_cross_tenant")
            .Should().Contain("cross_role text := 'osdb_x_cross_tenant';");
        TenantRlsSql.EnableTenantRls("t", crossTenantRole: "evil'; DROP TABLE t; --")
            .Should().Contain("cross_role text := 'evil''; DROP TABLE t; --';");
    }

    [Fact]
    public void Policies_only_leaves_the_enable_switch_to_the_runtime_applier()
    {
        var sql = TenantRlsSql.EnableTenantRls("manufacturing_lots", "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);

        sql.Should().NotContain("ALTER TABLE");
        sql.Should().Contain("\"TenantKey\" = NULLIF(current_setting('app.tenant_key', true), '')");
        sql.Should().Contain("CREATE POLICY tenant_isolation");
    }

    [Fact]
    public void Identifiers_and_schema_are_quoted()
    {
        TenantRlsSql.EnableTenantRls("odd\"table", schema: "app")
            .Should().Contain("ALTER TABLE \"app\".\"odd\"\"table\" FORCE ROW LEVEL SECURITY;")
            .And.Contain("target_schema text := 'app';");
        TenantRlsSql.EnableTenantRls("t").Should().Contain("target_schema text := current_schema();");
    }

    [Fact]
    public void Disable_turns_rls_off_and_drops_both_policies()
    {
        var sql = TenantRlsSql.DisableTenantRls("manufacturing_lots");

        sql.Should().Be(
            "ALTER TABLE \"manufacturing_lots\" NO FORCE ROW LEVEL SECURITY;\n" +
            "ALTER TABLE \"manufacturing_lots\" DISABLE ROW LEVEL SECURITY;\n" +
            "DROP POLICY IF EXISTS tenant_cross_read ON \"manufacturing_lots\";\n" +
            "DROP POLICY IF EXISTS tenant_isolation ON \"manufacturing_lots\";\n");
    }

    [Fact]
    public void Suspended_data_migration_restores_force_only_where_it_was_set()
    {
        var sql = TenantRlsSql.WithTenantRlsSuspended(
            ["child_table", "parent_table"],
            "UPDATE child_table SET tenant_key = 'x';");

        var rememberChild = sql.IndexOf("set_config('his_hope_rls.force_child_table', relforcerowsecurity::text, true)", StringComparison.Ordinal);
        var noForce = sql.IndexOf("ALTER TABLE \"child_table\" NO FORCE ROW LEVEL SECURITY;", StringComparison.Ordinal);
        var update = sql.IndexOf("UPDATE child_table SET tenant_key = 'x';", StringComparison.Ordinal);
        var restore = sql.IndexOf("IF current_setting('his_hope_rls.force_child_table', true) = 'true' THEN", StringComparison.Ordinal);
        rememberChild.Should().BeGreaterThan(-1);
        noForce.Should().BeGreaterThan(rememberChild);
        update.Should().BeGreaterThan(noForce);
        restore.Should().BeGreaterThan(update);
        sql.Should().Contain("ALTER TABLE \"parent_table\" NO FORCE ROW LEVEL SECURITY;");
        sql.Should().Contain("EXECUTE 'ALTER TABLE \"parent_table\" FORCE ROW LEVEL SECURITY';");
        sql.Should().NotContain(";;");
    }

    [Fact]
    public void Migration_builder_extensions_emit_sql_operations()
    {
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        builder.EnableTenantRls("a", enforcement: TenantRlsEnforcement.PoliciesOnly);
        builder.DisableTenantRls("b");
        builder.WithTenantRlsSuspended("c", "UPDATE c SET tenant_key = tenant_key");

        builder.Operations.Should().HaveCount(3).And.AllBeOfType<SqlOperation>();
        ((SqlOperation)builder.Operations[0]).Sql.Should().Be(
            TenantRlsSql.EnableTenantRls("a", enforcement: TenantRlsEnforcement.PoliciesOnly));
        ((SqlOperation)builder.Operations[1]).Sql.Should().Be(TenantRlsSql.DisableTenantRls("b"));
        ((SqlOperation)builder.Operations[2]).Sql.Should().Contain("UPDATE c SET tenant_key = tenant_key;");
    }
}

public sealed class TenantRlsModelTests
{
    [Fact]
    public void Entities_with_TenantKey_are_scoped_unless_declared_global()
    {
        using var db = new RlsModelContext();
        var model = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;

        model.GetTenantScopedTables().Should().BeEquivalentTo(
        [
            new TenantScopedTable("orders", null, "tenant_key"),
            new TenantScopedTable("order_lines", null, "TenantKey"),
        ]);
        model.FindEntityType(typeof(Uom))!.IsTenantGlobal().Should().BeTrue();
        model.FindEntityType(typeof(Uom))!.FindAnnotation(TenantRlsModelExtensions.TenantGlobalAnnotation)!.Value
            .Should().Be("Shared catalogue");
        model.FindEntityType(typeof(GlobalWithTenant))!.IsTenantScoped().Should().BeFalse();
        model.GetUndeclaredGlobalTables().Should().Equal("audit_log");
    }

    [Fact]
    public void Global_declaration_requires_a_reason()
    {
        var builder = new ModelBuilder();
        FluentActions.Invoking(() => builder.Entity<Uom>().IsTenantGlobal(" "))
            .Should().Throw<ArgumentException>();
    }

    private sealed class RlsModelContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseNpgsql("Host=localhost;Database=model-only;Username=u;Password=p");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(entity =>
            {
                entity.ToTable("orders");
                entity.Property(x => x.TenantKey).HasColumnName("tenant_key");
            });
            modelBuilder.Entity<OrderLine>().ToTable("order_lines");
            modelBuilder.Entity<Uom>(entity =>
            {
                entity.ToTable("uoms");
                entity.IsTenantGlobal("Shared catalogue");
            });
            modelBuilder.Entity<GlobalWithTenant>(entity =>
            {
                entity.ToTable("global_with_tenant");
                entity.IsTenantGlobal("Tenant column is informational only");
            });
            modelBuilder.Entity<AuditLog>().ToTable("audit_log");
        }
    }

    private sealed class Order { public Guid Id { get; set; } public string TenantKey { get; set; } = ""; }
    private sealed class OrderLine { public Guid Id { get; set; } public string TenantKey { get; set; } = ""; }
    private sealed class Uom { public Guid Id { get; set; } public string Code { get; set; } = ""; }
    private sealed class GlobalWithTenant { public Guid Id { get; set; } public string? TenantKey { get; set; } }
    private sealed class AuditLog { public Guid Id { get; set; } }
}
