using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceCatalogPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commercecatalog")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private PostgresCommerceCatalogPersistence persistence = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        var factory = new TestCommerceDbContextFactory(container.GetConnectionString());
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        persistence = new PostgresCommerceCatalogPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task Persists_catalog_by_tenant_and_updates_product()
    {
        var product = new CommerceProductSnapshot(Guid.NewGuid(), "tenant-a", "SKU-1", "Mango", "Dried mango", 85m, 72m, 10, true, true, GalleryImageUrls: []);
        await persistence.SaveProductsAsync([product]);

        (await persistence.GetProductsAsync("tenant-a")).Should().ContainSingle().Which.Should().BeEquivalentTo(product);
        (await persistence.GetProductsAsync("tenant-b")).Should().BeEmpty();

        var changed = product with { Name = "Mango premium", UnitPrice = 90m };
        await persistence.SaveProductsAsync([changed]);
        (await persistence.GetProductsAsync("tenant-a")).Single().Should().BeEquivalentTo(changed);
    }

    [Fact]
    public async Task Persists_media_fields_and_hides_inactive_products_from_buyer_reads()
    {
        var product = new CommerceProductSnapshot(
            Guid.NewGuid(), "tenant-m", "SKU-M", "Mango", "Dried mango", 85m, 72m, 10, true, true,
            Category: "xoai",
            PackSize: "Túi 100g",
            ImageUrl: "https://cdn.example.com/uploads/a.webp",
            GalleryImageUrls: ["https://cdn.example.com/uploads/b.webp", "https://cdn.example.com/uploads/c.webp"]);
        await persistence.SaveProductsAsync([product]);

        var stored = (await persistence.GetProductsAsync("tenant-m")).Should().ContainSingle().Subject;
        stored.Should().BeEquivalentTo(product);

        await persistence.SaveProductsAsync([product with { IsActive = false }]);
        (await persistence.GetProductsAsync("tenant-m")).Should().BeEmpty();
        (await persistence.GetAllProductsAsync("tenant-m")).Should().ContainSingle().Which.IsActive.Should().BeFalse();
    }

    private sealed class TestCommerceDbContextFactory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
