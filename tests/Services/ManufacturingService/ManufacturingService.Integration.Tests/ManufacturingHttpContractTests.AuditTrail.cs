using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using His.Hope.SharedKernel.Authorization;
using Npgsql;
using Xunit;

/// <summary>
/// Plan 2.2: the Manufacturing audit trail records old/new values with the signed-in actor and
/// links every row into a per-tenant SHA-256 chain that detects edits made directly in the database.
/// </summary>
public sealed partial class ManufacturingHttpContractTests
{
    private const string AuditTenant = "http-integration-tenant";
    private const string AuditOtherTenant = "selector-tenant";

    [Fact]
    public async Task Audit_trail_records_old_and_new_values_with_the_signed_in_actor()
    {
        var facilityId = await CreateFacilityAsync("FAC-AUDIT-1", "Audit plant", user: "plant-creator");

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/manufacturing/facilities/{facilityId}")
        {
            Content = JsonContent.Create(new { code = "FAC-AUDIT-1", name = "Audit plant renamed", active = false })
        };
        patch.Headers.Add(TestAuthHandler.UserHeader, "qa-auditor");
        (await client.SendAsync(patch)).StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityType=ManufacturingFacilityEntity&entityId={facilityId}");
        page.GetProperty("totalCount").GetInt32().Should().Be(2);
        var items = page.GetProperty("items");
        var updated = items[0];
        updated.GetProperty("action").GetString().Should().Be("Updated");
        updated.GetProperty("actor").GetString().Should().Be("qa-auditor");
        updated.GetProperty("entityId").GetGuid().Should().Be(facilityId);
        updated.GetProperty("hash").GetString().Should().MatchRegex("^[0-9a-f]{64}$");
        var changes = updated.GetProperty("changes").EnumerateArray()
            .ToDictionary(x => x.GetProperty("property").GetString()!, x => x);
        changes["Name"].GetProperty("old").GetString().Should().Be("Audit plant");
        changes["Name"].GetProperty("new").GetString().Should().Be("Audit plant renamed");
        changes["Active"].GetProperty("old").GetBoolean().Should().BeTrue();
        changes["Active"].GetProperty("new").GetBoolean().Should().BeFalse();
        changes.Should().NotContainKey("Code", "an unchanged value is not a change");

        var created = items[1];
        created.GetProperty("action").GetString().Should().Be("Created");
        created.GetProperty("actor").GetString().Should().Be("plant-creator");
        var createdName = created.GetProperty("changes").EnumerateArray().Single(x => x.GetProperty("property").GetString() == "Name");
        createdName.GetProperty("old").ValueKind.Should().Be(JsonValueKind.Null);
        createdName.GetProperty("new").GetString().Should().Be("Audit plant");
        updated.GetProperty("previousHash").GetString().Should().Be(created.GetProperty("hash").GetString());
        updated.GetProperty("sequence").GetInt64().Should().Be(created.GetProperty("sequence").GetInt64() + 1);
    }

    [Fact]
    public async Task Audit_trail_is_tenant_scoped_and_each_tenant_has_its_own_chain()
    {
        var ownFacility = await CreateFacilityAsync("FAC-AUDIT-OWN", "Own plant");
        var otherFacility = await CreateFacilityAsync("FAC-AUDIT-OTHER", "Other plant", tenant: AuditOtherTenant);

        var own = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityId={otherFacility}");
        own.GetProperty("totalCount").GetInt32().Should().Be(0, "another tenant's audit rows are never listed");

        var other = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityId={otherFacility}", tenant: AuditOtherTenant);
        other.GetProperty("totalCount").GetInt32().Should().Be(1);
        (await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityId={ownFacility}", tenant: AuditOtherTenant))
            .GetProperty("totalCount").GetInt32().Should().Be(0);

        (await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify", tenant: AuditOtherTenant))
            .GetProperty("verified").GetBoolean().Should().BeTrue();

        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM manufacturing_audit_events a
            JOIN manufacturing_audit_events b ON b.tenant_key <> a.tenant_key AND b.hash = a.previous_hash
            """, db);
        ((long)(await command.ExecuteScalarAsync())!).Should().Be(0, "a chain never links to another tenant's row");
    }

    [Fact]
    public async Task Audit_events_are_paged_on_the_server_newest_first()
    {
        for (var index = 1; index <= 5; index++)
            await CreateFacilityAsync($"FAC-PAGE-{index}", $"Paged plant {index}", user: "audit-pager");

        var first = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events?actor=audit-pager&page=1&pageSize=2");
        first.GetProperty("totalCount").GetInt32().Should().Be(5);
        first.GetProperty("page").GetInt32().Should().Be(1);
        first.GetProperty("pageSize").GetInt32().Should().Be(2);
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        var last = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events?actor=audit-pager&page=3&pageSize=2");
        last.GetProperty("items").GetArrayLength().Should().Be(1);

        var all = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events?actor=audit-pager&pageSize=1000");
        all.GetProperty("pageSize").GetInt32().Should().Be(200, "pageSize is capped at 200");
        var sequences = all.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("sequence").GetInt64()).ToList();
        sequences.Should().HaveCount(5).And.BeInDescendingOrder();
        var names = all.GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("changes").EnumerateArray().Single(c => c.GetProperty("property").GetString() == "Name").GetProperty("new").GetString())
            .ToList();
        names.Should().Equal("Paged plant 5", "Paged plant 4", "Paged plant 3", "Paged plant 2", "Paged plant 1");
    }

    [Fact]
    public async Task Verify_detects_a_row_edited_directly_in_the_database()
    {
        var facilityId = await CreateFacilityAsync("FAC-TAMPER", "Tamper plant");
        await CreateFacilityAsync("FAC-TAMPER-NEXT", "Next plant");

        var intact = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify");
        intact.GetProperty("verified").GetBoolean().Should().BeTrue();
        intact.GetProperty("checked").GetInt32().Should().BeGreaterThanOrEqualTo(2);
        intact.GetProperty("firstBrokenId").ValueKind.Should().Be(JsonValueKind.Null);

        var target = (await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityId={facilityId}")).GetProperty("items")[0];
        var targetId = target.GetProperty("id").GetGuid();
        var original = await ExecuteAuditSqlAsync("SELECT changes FROM manufacturing_audit_events WHERE id = @id", targetId);

        await ExecuteAuditSqlAsync("UPDATE manufacturing_audit_events SET changes = replace(changes, 'Tamper plant', 'Forged plant') WHERE id = @id", targetId);
        var broken = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify");
        broken.GetProperty("verified").GetBoolean().Should().BeFalse();
        broken.GetProperty("firstBrokenId").GetGuid().Should().Be(targetId);
        broken.GetProperty("reason").GetString().Should().Be("hash-mismatch");

        // A shared test database (MANUFACTURING_TEST_POSTGRES_CONNECTION) must stay intact for other tests.
        await ExecuteAuditSqlAsync("UPDATE manufacturing_audit_events SET changes = @value WHERE id = @id", targetId, original);
        (await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify")).GetProperty("verified").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Concurrent_writes_keep_one_gapless_chain_per_tenant()
    {
        await Task.WhenAll(Enumerable.Range(1, 12).Select(index => CreateFacilityAsync($"FAC-PAR-{index}", $"Parallel plant {index}", user: "audit-parallel")));

        var verify = await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify");
        verify.GetProperty("verified").GetBoolean().Should().BeTrue();
        var sequences = (await GetAuditJsonAsync("/api/v1/manufacturing/audit-events?actor=audit-parallel&pageSize=200"))
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("sequence").GetInt64()).ToList();
        sequences.Should().HaveCount(12).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Audit_routes_require_the_audit_read_permission()
    {
        foreach (var url in new[] { "/api/v1/manufacturing/audit-events", "/api/v1/manufacturing/audit-events/verify" })
        {
            using var denied = new HttpRequestMessage(HttpMethod.Get, url);
            denied.Headers.Add(TestAuthHandler.PermissionsHeader, HisHopePermissions.Manufacturing.MasterDataManage);
            (await client.SendAsync(denied)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            using var allowed = new HttpRequestMessage(HttpMethod.Get, url);
            allowed.Headers.Add(TestAuthHandler.PermissionsHeader, HisHopePermissions.Manufacturing.AuditRead);
            (await client.SendAsync(allowed)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    private async Task<Guid> CreateFacilityAsync(string code, string name, string? user = null, string tenant = AuditTenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/manufacturing/facilities")
        {
            Content = JsonContent.Create(new { tenantKey = tenant, code, name, active = true })
        };
        if (user is not null) request.Headers.Add(TestAuthHandler.UserHeader, user);
        if (tenant != AuditTenant) request.Headers.Add("X-HisHope-Tenant", tenant);
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadJson(response)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> GetAuditJsonAsync(string url, string tenant = AuditTenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (tenant != AuditTenant) request.Headers.Add("X-HisHope-Tenant", tenant);
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJson(response);
    }

    /// <summary>Raw SQL on the audit table, as the table owner and (for RLS runs) inside the test tenant.</summary>
    private async Task<string?> ExecuteAuditSqlAsync(string sql, Guid id, string? value = null)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using (var tenant = new NpgsqlCommand($"SELECT set_config('app.tenant_key', '{AuditTenant}', false)", db))
            await tenant.ExecuteScalarAsync();
        await using var command = new NpgsqlCommand(sql, db);
        command.Parameters.AddWithValue("id", id);
        if (value is not null) command.Parameters.AddWithValue("value", value);
        return await command.ExecuteScalarAsync() as string;
    }
}
