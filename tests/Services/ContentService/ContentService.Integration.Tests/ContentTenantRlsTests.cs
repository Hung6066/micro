using His.Hope.AspNetCore.Tenancy;
using His.Hope.ContentService.Application;
using His.Hope.ContentService.Domain;
using His.Hope.ContentService.Infrastructure;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Xunit;

namespace ContentService.Integration.Tests;

/// <summary>Shared database for <see cref="ContentTenantRlsTests"/>: RLS enforced, two tenants seeded.</summary>
public sealed class ContentTenantRlsFixture : IAsyncLifetime
{
    public const string TenantA = "cnt-rls-tenant-a";
    public const string TenantB = "cnt-rls-tenant-b";

    public ContentRlsTestDatabase Database { get; private set; } = null!;
    public IReadOnlyList<TenantScopedTable> ScopedTables { get; private set; } = [];
    public Dictionary<string, Guid> ArticleIds { get; } = [];

    public async Task InitializeAsync()
    {
        Database = await ContentRlsTestDatabase.CreateAsync("content_rls");
        await using (var db = Database.CreateContext(Database.OwnerConnectionString))
            ScopedTables = db.GetService<IDesignTimeModel>().Model.GetTenantScopedTables();
        var store = new PostgresContentStore(Database.Factory(Database.OwnerConnectionString));
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var scope = HisHopeTenantScope.Begin(tenant);
            store.UpsertBanner(null, tenant, new UpsertBannerRequest("s", "https://example.test/b.jpg", "e", "t", "st", 0, true));
            store.UpsertStory(null, tenant, new UpsertStoryBlockRequest("b", "t", "body", "tag", "https://example.test/s.jpg", 0, true));
            ArticleIds[tenant] = store.UpsertArticle(null, tenant, Article("rls-article", ContentArticleStatuses.Published)).Id;
            store.CreateInquiry(tenant, new CreatePartnershipInquiryRequest("Co", "Name", "a@example.test", "", "distributor", "hi"));
            store.RegisterMedia(tenant, "a.jpg", "image/jpeg", "https://example.test/a.jpg", 10);
            store.SubscribeNewsletter(tenant, "reader@example.test");
        }
    }

    public Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        return Task.CompletedTask;
    }

    public static UpsertArticleRequest Article(string slug, string status) =>
        new(slug, "Title", "Excerpt", "<p>Body</p>", "News", "https://example.test/a.jpg", "vi-VN", status, null, null, null, null);
}

/// <summary>
/// ADR 019 P0/P1 tests for Content against PostgreSQL (DATABASE_CONTENT_URL or
/// CONTENT_TEST_POSTGRES_CONNECTION must be a superuser connection used only to create roles).
/// The application connects as the table OWNER, so isolation depends on FORCE ROW LEVEL SECURITY.
/// </summary>
public sealed class ContentTenantRlsTests(ContentTenantRlsFixture fixture) : IClassFixture<ContentTenantRlsFixture>
{
    private const string TenantA = ContentTenantRlsFixture.TenantA;
    private const string TenantB = ContentTenantRlsFixture.TenantB;
    private ContentRlsTestDatabase Db => fixture.Database;

    public static TheoryData<string> Roles => new() { "owner", "app" };

    private string Connection(string role) => role == "owner" ? Db.OwnerConnectionString : Db.AppConnectionString;

    [Fact]
    public async Task Every_tenant_scoped_table_has_forced_rls_and_both_policies()
    {
        Assert.Equal<string[]>(
            ["content_articles", "content_banners", "content_media_assets", "content_newsletter_subscriptions",
             "content_partnership_inquiries", "content_story_blocks"],
            fixture.ScopedTables.Select(x => x.Table).Order().ToArray());
        Assert.All(fixture.ScopedTables, table => Assert.Equal("tenant_key", table.TenantColumn));

        await using var connection = new NpgsqlConnection(Db.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   coalesce(array_agg(p.polname ORDER BY p.polname) FILTER (WHERE p.polname IS NOT NULL), '{}')
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
            LEFT JOIN pg_policy p ON p.polrelid = c.oid
            WHERE c.relkind = 'r'
            GROUP BY c.relname, c.relrowsecurity, c.relforcerowsecurity
            """, connection);
        var states = new Dictionary<string, (bool Enabled, bool Forced, string[] Policies)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                states[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2), reader.GetFieldValue<string[]>(3));
        }

        foreach (var table in fixture.ScopedTables)
        {
            Assert.True(states[table.Table].Enabled, table.Table);
            Assert.True(states[table.Table].Forced, table.Table);
            Assert.Equal<string[]>(["tenant_cross_read", "tenant_isolation"], states[table.Table].Policies);
        }

        Assert.False(states["content_publishing_outbox"].Enabled, "the outbox is declared global");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Tenant_cannot_read_update_or_delete_another_tenants_rows_in_any_table(string role)
    {
        await using var db = Db.CreateContext(Connection(role));
        using (HisHopeTenantScope.Begin(TenantA))
        {
            await db.Database.OpenConnectionAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            foreach (var table in fixture.ScopedTables)
            {
                Assert.Equal(0, await CountAsync(db, table.Table, TenantB));
                Assert.Equal(await CountAsync(db, table.Table, TenantA), await CountAsync(db, table.Table, null));
#pragma warning disable EF1002 // table names come from the EF model.
                Assert.Equal(0, await db.Database.ExecuteSqlRawAsync($"UPDATE {table.Table} SET tenant_key = tenant_key WHERE tenant_key = {{0}}", TenantB));
                Assert.Equal(0, await db.Database.ExecuteSqlRawAsync($"DELETE FROM {table.Table} WHERE tenant_key = {{0}}", TenantB));
#pragma warning restore EF1002
            }

            await transaction.RollbackAsync();
            await db.Database.CloseConnectionAsync();
        }

        using (HisHopeTenantScope.Begin(TenantB))
        {
            foreach (var table in fixture.ScopedTables)
                Assert.True(await CountAsync(db, table.Table, TenantB) > 0, $"{table.Table} was seeded for {TenantB}");
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Writing_a_row_for_another_tenant_or_without_a_tenant_is_refused(string role)
    {
        using (HisHopeTenantScope.Begin(TenantA))
        {
            await using var db = Db.CreateContext(Connection(role), integrityChecked: false);
            db.MediaAssets.Add(Media(TenantB));
            await AssertRlsViolationAsync(() => db.SaveChangesAsync());
        }

        await using (var db = Db.CreateContext(Connection(role), integrityChecked: false))
        {
            foreach (var table in fixture.ScopedTables)
                Assert.Equal(0, await CountAsync(db, table.Table, null));
            db.MediaAssets.Add(Media(TenantA));
            await AssertRlsViolationAsync(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Cross_tenant_role_reads_every_tenant_but_cannot_write()
    {
        await using var db = Db.CreateContext(Db.CrossTenantConnectionString, integrityChecked: false);
        Assert.True(await CountAsync(db, "content_articles", TenantA) > 0);
        Assert.True(await CountAsync(db, "content_articles", TenantB) > 0);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE content_articles SET title = title"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public void A_foreign_id_is_indistinguishable_from_an_unknown_id_in_the_store()
    {
        var store = new PostgresContentStore(Db.Factory(Db.OwnerConnectionString));
        using var scope = HisHopeTenantScope.Begin(TenantA);
        var foreign = fixture.ArticleIds[TenantB];
        Assert.Null(store.GetArticle(foreign, TenantA));
        Assert.Null(store.GetArticle(Guid.NewGuid(), TenantA));
        Assert.False(store.DeleteArticle(foreign, TenantA));
        Assert.Null(store.UpdateInquiryStatus(Guid.NewGuid(), TenantA, ContentInquiryStatuses.New));
        Assert.All(store.ListArticles(TenantA, publishedOnly: false, locale: null), article => Assert.Equal(TenantA, article.TenantKey));
    }

    [Fact]
    public void Newsletter_unsubscribe_removes_the_address_only_in_the_callers_tenant()
    {
        var store = new PostgresContentStore(Db.Factory(Db.OwnerConnectionString));
        var email = $"both-{Guid.NewGuid():N}@example.test";
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var scope = HisHopeTenantScope.Begin(tenant);
            store.SubscribeNewsletter(tenant, email);
        }

        using (HisHopeTenantScope.Begin(TenantA))
        {
            store.UnsubscribeNewsletter(TenantA, email);
            store.UnsubscribeNewsletter(TenantA, email);
        }

        using (HisHopeTenantScope.Begin(TenantA))
        {
            using var db = Db.CreateContext(Db.OwnerConnectionString);
            Assert.False(db.NewsletterSubscriptions.Any(x => x.Email == email));
        }
        using (HisHopeTenantScope.Begin(TenantB))
        {
            using var db = Db.CreateContext(Db.OwnerConnectionString);
            Assert.True(db.NewsletterSubscriptions.Any(x => x.TenantKey == TenantB && x.Email == email));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Store_never_treats_an_empty_tenant_as_all_tenants(string tenant)
    {
        var store = new PostgresContentStore(Db.Factory(Db.OwnerConnectionString));
        Assert.Throws<ArgumentException>(() => store.ListArticles(tenant, publishedOnly: false, locale: null));
        Assert.Throws<ArgumentException>(() => store.ListInquiries(tenant));
        Assert.Throws<ArgumentException>(() => store.GetHome(tenant));
    }

    [Fact]
    public async Task Save_changes_refuses_a_row_of_another_tenant_or_without_a_tenant()
    {
        using (HisHopeTenantScope.Begin(TenantA))
        {
            await using var db = Db.CreateContext(Db.OwnerConnectionString);
            db.MediaAssets.Add(Media(TenantB));
            var error = await Assert.ThrowsAsync<ContentTenantIntegrityException>(() => db.SaveChangesAsync());
            Assert.StartsWith("tenant_key_mismatch", error.Message);
        }

        await using (var db = Db.CreateContext(Db.OwnerConnectionString))
        {
            db.MediaAssets.Add(Media(" "));
            var error = await Assert.ThrowsAsync<ContentTenantIntegrityException>(() => db.SaveChangesAsync());
            Assert.StartsWith("tenant_key_required", error.Message);
        }
    }

    private static ContentMediaAssetEntity Media(string tenant) => new()
    {
        Id = Guid.NewGuid(), TenantKey = tenant, FileName = "x.jpg", ContentType = "image/jpeg",
        PublicUrl = "https://example.test/x.jpg", SizeBytes = 1, UploadedAt = DateTimeOffset.UtcNow,
    };

    private static async Task<int> CountAsync(ContentDbContext db, string table, string? tenant)
    {
#pragma warning disable EF1002 // table names come from the EF model.
        return tenant is null
            ? await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table}").SingleAsync()
            : await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table} WHERE tenant_key = {{0}}", tenant).SingleAsync();
#pragma warning restore EF1002
    }

    private static async Task AssertRlsViolationAsync(Func<Task> action)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(action);
        var postgres = exception as PostgresException ?? exception.InnerException as PostgresException;
        Assert.NotNull(postgres);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, postgres!.SqlState);
        Assert.Contains("row-level security", postgres.MessageText);
    }
}
