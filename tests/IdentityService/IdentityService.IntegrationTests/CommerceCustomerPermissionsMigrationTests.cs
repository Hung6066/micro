using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Persistence.Migrations;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Buyer-company, credit and receivables permissions split off commerce.orders.update: every role that held
/// it must hold all three afterwards, and no other role gains them.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class CommerceCustomerPermissionsMigrationTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Roles_with_order_update_get_the_new_permissions_and_others_do_not()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Contains("20261204120000_SeedCommerceCustomerAndCreditPermissions", await db.Database.GetAppliedMigrationsAsync());

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        foreach (var name in new[] { "CommerceSalesTest", "CommerceViewerTest" })
            if (await roles.FindByNameAsync(name) is null)
                Assert.True((await roles.CreateAsync(new Role { Name = name })).Succeeded, name);
        var sales = (await roles.FindByNameAsync("CommerceSalesTest"))!;
        if (!await db.RolePermissions.AnyAsync(rp => rp.RoleId == sales.Id && rp.PermissionCode == SeedCommerceCustomerAndCreditPermissions.SourcePermission))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO role_permissions (role_id, permission_code, created_at, created_by, is_deleted) VALUES ({sales.Id}, {SeedCommerceCustomerAndCreditPermissions.SourcePermission}, now(), 'test', FALSE) ON CONFLICT DO NOTHING");
        }

        // Re-running is safe and picks up roles that gained commerce.orders.update since.
        await db.Database.ExecuteSqlRawAsync(SeedCommerceCustomerAndCreditPermissions.UpSql());
        await db.Database.ExecuteSqlRawAsync(SeedCommerceCustomerAndCreditPermissions.UpSql());

        var codes = SeedCommerceCustomerAndCreditPermissions.Permissions.Select(p => p.Code).ToArray();
        Assert.All(codes, code => Assert.True(HisHopePermissions.IsValid(code), code));
        Assert.Equal(codes.Length, await db.Permissions.CountAsync(p => codes.Contains(p.Code)));

        async Task<string[]> GrantsOf(string role) =>
            await (from rp in db.RolePermissions
                   join r in db.Roles on rp.RoleId equals r.Id
                   where r.Name == role && codes.Contains(rp.PermissionCode)
                   select rp.PermissionCode).ToArrayAsync();

        Assert.Equal(codes.OrderBy(c => c), (await GrantsOf("CommerceSalesTest")).OrderBy(c => c));
        Assert.Empty(await GrantsOf("CommerceViewerTest"));
    }
}
