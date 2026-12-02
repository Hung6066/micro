using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>A table protected by the tenant_isolation policy.</summary>
public sealed record TenantScopedTable(string Table, string? Schema, string TenantColumn);

/// <summary>
/// Declares which tables are tenant-scoped (ADR 019 §2). Convention: an entity mapped to a
/// table with a <c>TenantKey</c> property is tenant-scoped unless it is explicitly declared
/// global with <see cref="IsTenantGlobal{TEntity}"/>. The declaration is a model annotation, so
/// it also appears in the EF model snapshot, which the CI check reads.
/// </summary>
public static class TenantRlsModelExtensions
{
    public const string TenantKeyPropertyName = "TenantKey";

    /// <summary>Annotation holding the reason a table has no tenant_key and no RLS.</summary>
    public const string TenantGlobalAnnotation = "HisHope:TenantGlobal";

    /// <summary>
    /// Declares the entity's table global: shared by every tenant, no tenant_key, no RLS.
    /// The reason is kept in the model so reviewers and the CI report can see it.
    /// </summary>
    public static EntityTypeBuilder<TEntity> IsTenantGlobal<TEntity>(
        this EntityTypeBuilder<TEntity> builder,
        string reason)
        where TEntity : class
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A global table needs a documented reason.", nameof(reason));
        builder.HasAnnotation(TenantGlobalAnnotation, reason.Trim());
        return builder;
    }

    public static bool IsTenantGlobal(this IReadOnlyEntityType entityType) =>
        entityType.FindAnnotation(TenantGlobalAnnotation) is not null;

    /// <summary>
    /// True when the entity owns a table and has a <c>TenantKey</c> property and is not
    /// declared global.
    /// </summary>
    public static bool IsTenantScoped(this IReadOnlyEntityType entityType)
    {
        if (entityType.IsTenantGlobal() || entityType.GetTableName() is null)
            return false;
        if (entityType.FindOwnership() is { } ownership &&
            string.Equals(entityType.GetTableName(), ownership.PrincipalEntityType.GetTableName(), StringComparison.Ordinal))
            return false;
        return entityType.FindProperty(TenantKeyPropertyName) is not null;
    }

    /// <summary>The tenant-scoped tables of a model with their physical tenant column.</summary>
    public static IReadOnlyList<TenantScopedTable> GetTenantScopedTables(this IModel model)
    {
        var tables = new Dictionary<(string?, string), TenantScopedTable>();
        foreach (var entityType in model.GetEntityTypes().Where(type => type.IsTenantScoped()))
        {
            var table = entityType.GetTableName()!;
            var schema = entityType.GetSchema();
            var store = StoreObjectIdentifier.Table(table, schema);
            var column = entityType.FindProperty(TenantKeyPropertyName)!.GetColumnName(store)
                ?? TenantKeyPropertyName;
            tables.TryAdd((schema, table), new TenantScopedTable(table, schema, column));
        }

        return tables.Values.OrderBy(x => x.Schema).ThenBy(x => x.Table, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Tables without a tenant column that are not declared global (CI gap list).</summary>
    public static IReadOnlyList<string> GetUndeclaredGlobalTables(this IModel model) =>
        model.GetEntityTypes()
            .Where(type => type.GetTableName() is not null && type.FindOwnership() is null)
            .Where(type => !type.IsTenantGlobal() && type.FindProperty(TenantKeyPropertyName) is null)
            .Select(type => type.GetTableName()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
}
