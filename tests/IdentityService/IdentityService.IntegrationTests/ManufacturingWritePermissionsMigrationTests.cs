using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Persistence.Migrations;
using His.Hope.SharedKernel.Authorization;
using His.Hope.IdentityService.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Every Manufacturing write requires a permission since migration 20261203110000. The migration must
/// add the nine catalog permissions, grant all of them to Admin and the job-specific ones to the
/// manufacturing role templates, keep the shared UOM permission Admin-only, and be safe to re-run.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class ManufacturingWritePermissionsMigrationTests(IdentityServiceTestFixture fixture)
{
    private const string MigrationId = "20261203110000_SeedManufacturingWritePermissions";

    [Fact]
    public async Task Migration_adds_the_permissions_and_grants_them_by_role()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Contains(MigrationId, await db.Database.GetAppliedMigrationsAsync());

        // Production already has these role templates; make sure the test database does too.
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        foreach (var name in SeedManufacturingWritePermissions.Grants.Select(g => g.Role).Append("ManufacturingQualityInspector"))
            if (await roles.FindByNameAsync(name) is null)
                Assert.True((await roles.CreateAsync(new Role { Name = name })).Succeeded, name);

        // Running the SQL twice must not fail or duplicate.
        await db.Database.ExecuteSqlRawAsync(SeedManufacturingWritePermissions.UpSql());
        await db.Database.ExecuteSqlRawAsync(SeedManufacturingWritePermissions.UpSql());

        var codes = SeedManufacturingWritePermissions.Permissions.Select(p => p.Code).ToArray();
        Assert.Equal(codes.Length, await db.Permissions.CountAsync(p => codes.Contains(p.Code)));
        Assert.All(codes, code => Assert.True(HisHopePermissions.IsValid(code), code));

        async Task<string[]> GrantsOf(string role) =>
            await (from rp in db.RolePermissions
                   join r in db.Roles on rp.RoleId equals r.Id
                   where r.Name == role && codes.Contains(rp.PermissionCode)
                   select rp.PermissionCode).ToArrayAsync();

        Assert.Equal(codes.OrderBy(c => c), (await GrantsOf("Admin")).OrderBy(c => c));

        var plantManager = await GrantsOf("ManufacturingPlantManager");
        Assert.Contains(HisHopePermissions.Manufacturing.ProcurementApprove, plantManager);
        Assert.DoesNotContain(HisHopePermissions.Manufacturing.UomManage, plantManager);

        Assert.Equal(new[] { HisHopePermissions.Manufacturing.RecipeManage }, await GrantsOf("ManufacturingRecipeManager"));
        Assert.Empty(await GrantsOf("ManufacturingQualityInspector"));
    }
}
