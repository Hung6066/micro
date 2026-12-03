using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

/// <summary>
/// Plan 2.6 (optimistic concurrency: rowVersion / ETag / If-Match, 409 concurrency_conflict) and
/// plan 2.8 (soft delete of purchase order lines and quality test results, retention purge).
/// </summary>
public sealed partial class ManufacturingHttpContractTests
{
    private const string ConcurrencyTenant = "http-integration-tenant";
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> supplierCodes = new();

    [Fact]
    public async Task Supplier_responses_carry_row_version_and_matching_etag()
    {
        var created = await client.PostAsJsonAsync("/api/v1/manufacturing/suppliers", new
        {
            tenantKey = ConcurrencyTenant, code = "SUP-ETAG", name = "ETag supplier", active = true
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdJson = await ReadJson(created);
        var createdVersion = createdJson.GetProperty("rowVersion").GetString();
        createdVersion.Should().MatchRegex("^[0-9]+$");
        created.Headers.ETag!.Tag.Should().Be($"\"{createdVersion}\"");

        var supplierId = createdJson.GetProperty("id").GetGuid();
        var updated = await PatchSupplierAsync(supplierId, "ETag supplier renamed", ifMatch: created.Headers.ETag.Tag, code: "SUP-ETAG");
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        var updatedVersion = (await ReadJson(updated)).GetProperty("rowVersion").GetString();
        updatedVersion.Should().NotBe(createdVersion, "every update moves the record to a new version");
        updated.Headers.ETag!.Tag.Should().Be($"\"{updatedVersion}\"");

        var list = await client.GetAsync("/api/v1/manufacturing/suppliers");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var listJson = await ReadJson(list);
        var items = listJson.ValueKind == JsonValueKind.Array ? listJson : listJson.GetProperty("items");
        items.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == supplierId)
            .GetProperty("rowVersion").GetString().Should().Be(updatedVersion, "list rows carry the version the UI sends back");
    }

    [Fact]
    public async Task Second_update_with_the_same_version_gets_409_concurrency_conflict()
    {
        var (supplierId, etag) = await CreateSupplierAsync("SUP-CONFLICT");

        var first = await PatchSupplierAsync(supplierId, "First editor", ifMatch: etag);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var currentVersion = (await ReadJson(first)).GetProperty("rowVersion").GetString();

        var second = await PatchSupplierAsync(supplierId, "Second editor", ifMatch: etag);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        second.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await ReadJson(second);
        problem.GetProperty("errorCode").GetString().Should().Be("concurrency_conflict");
        problem.GetProperty("rowVersion").GetString().Should().Be(currentVersion);
        second.Headers.ETag!.Tag.Should().Be($"\"{currentVersion}\"");

        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT name FROM manufacturing_suppliers WHERE id = @id", db);
        command.Parameters.AddWithValue("id", supplierId);
        ((string?)await command.ExecuteScalarAsync()).Should().Be("First editor", "the stale write did not overwrite");
    }

    [Fact]
    public async Task Racing_updates_with_the_same_version_let_exactly_one_win()
    {
        var (supplierId, etag) = await CreateSupplierAsync("SUP-RACE");

        var responses = await Task.WhenAll(Enumerable.Range(1, 4)
            .Select(index => PatchSupplierAsync(supplierId, $"Racer {index}", ifMatch: etag)));

        responses.Count(x => x.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(x => x.StatusCode == HttpStatusCode.Conflict).Should().Be(3);
        foreach (var conflict in responses.Where(x => x.StatusCode == HttpStatusCode.Conflict))
            (await ReadJson(conflict)).GetProperty("errorCode").GetString().Should().Be("concurrency_conflict");
    }

    [Fact]
    public async Task Update_without_if_match_still_succeeds_and_a_malformed_one_is_rejected()
    {
        var (supplierId, etag) = await CreateSupplierAsync("SUP-NO-VERSION");

        var withoutVersion = await PatchSupplierAsync(supplierId, "No version sent", ifMatch: null);
        withoutVersion.StatusCode.Should().Be(HttpStatusCode.OK, "clients that do not send If-Match keep working");
        var wildcard = await PatchSupplierAsync(supplierId, "Wildcard", ifMatch: "*");
        wildcard.StatusCode.Should().Be(HttpStatusCode.OK);
        var stale = await PatchSupplierAsync(supplierId, "Stale", ifMatch: etag);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var malformed = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/manufacturing/suppliers/{supplierId}")
        {
            Content = JsonContent.Create(new { code = "SUP-NO-VERSION", name = "Malformed", active = true })
        };
        malformed.Headers.TryAddWithoutValidation("If-Match", "\"not-a-version\"");
        var malformedResponse = await client.SendAsync(malformed);
        malformedResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadJson(malformedResponse)).GetProperty("errorCode").GetString().Should().Be("invalid_if_match");
    }

    [Fact]
    public async Task Lot_disposition_accepts_if_match_alongside_expected_updated_at()
    {
        var lot = await client.PostAsJsonAsync("/api/v1/manufacturing/lots", new
        {
            tenantKey = ConcurrencyTenant, sku = "RM-CONC-LOT", quantity = 10m, uom = "kg", disposition = "Quarantined"
        });
        lot.StatusCode.Should().Be(HttpStatusCode.Created);
        var lotJson = await ReadJson(lot);
        var lotId = lotJson.GetProperty("id").GetGuid();
        var version = lotJson.GetProperty("rowVersion").GetString();

        using var release = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/manufacturing/lots/{lotId}/disposition")
        {
            Content = JsonContent.Create(new { disposition = "Hold", actor = "qa", reasonCode = "conc-test" })
        };
        release.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var released = await client.SendAsync(release);
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        released.Headers.ETag!.Tag.Should().NotBe($"\"{version}\"");

        using var stale = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/manufacturing/lots/{lotId}/disposition")
        {
            Content = JsonContent.Create(new { disposition = "Released", actor = "qa", reasonCode = "conc-test" })
        };
        stale.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var staleResponse = await client.SendAsync(stale);
        staleResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadJson(staleResponse)).GetProperty("errorCode").GetString().Should().Be("concurrency_conflict");
    }

    [Fact]
    public async Task Replacing_purchase_order_lines_soft_deletes_the_old_lines_and_audits_them()
    {
        var (supplierId, _) = await CreateSupplierAsync("SUP-SOFT-PO", approve: true);
        var draft = await client.PostAsJsonAsync("/api/v1/manufacturing/purchase-orders", new
        {
            tenantKey = ConcurrencyTenant, orderNumber = "PO-SOFT", supplierId, status = "Draft",
            currency = "VND", lines = new[] { new { materialSku = "RM-STATUS", orderedQuantity = 2m, uom = "kg", unitPrice = 1m } }
        });
        draft.StatusCode.Should().Be(HttpStatusCode.Created, await draft.Content.ReadAsStringAsync());
        var draftJson = await ReadJson(draft);
        var orderId = draftJson.GetProperty("id").GetGuid();
        var oldLineId = draftJson.GetProperty("lines")[0].GetProperty("id").GetGuid();

        using var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/manufacturing/purchase-orders/{orderId}")
        {
            Content = JsonContent.Create(new
            {
                supplierId, orderNumber = "PO-SOFT", currency = "VND",
                lines = new[] { new { materialSku = "RM-STATUS", orderedQuantity = 3m, uom = "kg", unitPrice = 2m } }
            })
        };
        edit.Headers.TryAddWithoutValidation("If-Match", draft.Headers.ETag!.Tag);
        var edited = await client.SendAsync(edit);
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        var editedLines = (await ReadJson(edited)).GetProperty("lines");
        editedLines.GetArrayLength().Should().Be(1);
        var newLineId = editedLines[0].GetProperty("id").GetGuid();
        newLineId.Should().NotBe(oldLineId);

        // The row stays, marked deleted with who and when.
        var row = await ReadLifecycleAsync("manufacturing_purchase_order_lines", oldLineId);
        row.Should().NotBeNull("a soft delete keeps the row");
        row!.Value.IsDeleted.Should().BeTrue();
        row.Value.DeletedAt.Should().NotBeNull();
        row.Value.DeletedBy.Should().Be("manufacturing-http-test");

        // Hidden from reads.
        var list = await client.GetAsync("/api/v1/manufacturing/purchase-orders");
        var listJson = await ReadJson(list);
        var orders = listJson.ValueKind == JsonValueKind.Array ? listJson : listJson.GetProperty("items");
        var listedLines = orders.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == orderId).GetProperty("lines");
        listedLines.EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Should().Equal(newLineId);

        // Audited as a deletion.
        var audit = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityType=ManufacturingPurchaseOrderLineEntity&entityId={oldLineId}");
        audit.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).Should().Contain("Deleted");
    }

    [Fact]
    public async Task Re_recording_quality_results_soft_deletes_the_replaced_results()
    {
        var lot = await client.PostAsJsonAsync("/api/v1/manufacturing/lots", new
        {
            tenantKey = ConcurrencyTenant, sku = "RM-QC-SOFT", quantity = 50m, uom = "kg", disposition = "Quarantined"
        });
        lot.StatusCode.Should().Be(HttpStatusCode.Created);
        var lotId = (await ReadJson(lot)).GetProperty("id").GetGuid();

        var first = await RecordInspectionAsync(lotId, "Pending", 14m);
        var firstJson = await ReadJson(first);
        var inspectionId = firstJson.GetProperty("id").GetGuid();
        var replacedResultId = await SingleResultIdAsync(inspectionId);

        var second = await RecordInspectionAsync(lotId, "Pass", 12m);
        (await ReadJson(second)).GetProperty("id").GetGuid().Should().Be(inspectionId, "the pending inspection is re-recorded");

        var row = await ReadLifecycleAsync("manufacturing_quality_test_results", replacedResultId);
        row.Should().NotBeNull();
        row!.Value.IsDeleted.Should().BeTrue();
        row.Value.DeletedAt.Should().NotBeNull();

        using (HisHopeTenantScope.Begin(ConcurrencyTenant))
        using (var scope = factory.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var visible = await db.QualityTestResults.Where(x => x.QualityInspectionId == inspectionId).ToListAsync();
            visible.Should().ContainSingle().Which.MeasuredValue.Should().Be(12m);
            (await db.QualityTestResults.IgnoreQueryFilters().CountAsync(x => x.QualityInspectionId == inspectionId)).Should().Be(2);
        }

        var audit = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityType=ManufacturingQualityTestResultEntity&entityId={replacedResultId}");
        audit.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).Should().Contain("Deleted");
    }

    [Fact]
    public async Task Retention_purge_removes_only_soft_deleted_rows_older_than_the_retention_period()
    {
        var lot = await client.PostAsJsonAsync("/api/v1/manufacturing/lots", new
        {
            tenantKey = ConcurrencyTenant, sku = "RM-RETENTION", quantity = 50m, uom = "kg", disposition = "Quarantined"
        });
        var lotId = (await ReadJson(lot)).GetProperty("id").GetGuid();
        var inspectionId = (await ReadJson(await RecordInspectionAsync(lotId, "Pending", 14m))).GetProperty("id").GetGuid();
        var oldDeleted = await SingleResultIdAsync(inspectionId);
        await RecordInspectionAsync(lotId, "Pending", 13m);
        var recentDeleted = await SingleResultIdAsync(inspectionId);
        await RecordInspectionAsync(lotId, "Pass", 12m);
        var active = await SingleResultIdAsync(inspectionId);
        new[] { oldDeleted, recentDeleted, active }.Should().OnlyHaveUniqueItems();

        await ExecuteTenantSqlAsync(
            "UPDATE manufacturing_quality_test_results SET deleted_at = now() - interval '8 years' WHERE id = @id", oldDeleted);
        await ExecuteTenantSqlAsync(
            "UPDATE manufacturing_quality_test_results SET deleted_at = now() - interval '6 years' WHERE id = @id", recentDeleted);
        var auditRowsBefore = await CountAuditRowsAsync();

        var purge = factory.Services.GetRequiredService<ManufacturingRetentionPurge>();
        var summary = await purge.PurgeAsync(DateTimeOffset.UtcNow, retentionYears: 7);

        summary.QualityTestResults.Should().Be(1);
        (await ReadLifecycleAsync("manufacturing_quality_test_results", oldDeleted)).Should().BeNull("deleted 8 years ago, past the 7-year retention");
        (await ReadLifecycleAsync("manufacturing_quality_test_results", recentDeleted)).Should().NotBeNull("still inside the retention period");
        (await ReadLifecycleAsync("manufacturing_quality_test_results", active))!.Value.IsDeleted.Should().BeFalse();
        (await CountAuditRowsAsync()).Should().Be(auditRowsBefore + 1, "audit rows are never purged; the purge itself is audited");
        (await GetAuditJsonAsync("/api/v1/manufacturing/audit-events/verify")).GetProperty("verified").GetBoolean().Should().BeTrue();

        (await purge.PurgeAsync(DateTimeOffset.UtcNow, retentionYears: 7)).Total.Should().Be(0, "a second run finds nothing");
    }

    private async Task<(Guid Id, string ETag)> CreateSupplierAsync(string code, bool approve = false)
    {
        var created = await client.PostAsJsonAsync("/api/v1/manufacturing/suppliers", new
        {
            tenantKey = ConcurrencyTenant, code, name = $"{code} supplier", active = true
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await ReadJson(created)).GetProperty("id").GetGuid();
        supplierCodes[id] = code;
        var etag = created.Headers.ETag!.Tag;
        if (approve)
        {
            (await client.PostAsJsonAsync($"/api/v1/manufacturing/suppliers/{id}/approval", new { status = "PendingApproval" })).StatusCode.Should().Be(HttpStatusCode.OK);
            var approved = await client.PostAsJsonAsync($"/api/v1/manufacturing/suppliers/{id}/approval", new { status = "Approved" });
            approved.StatusCode.Should().Be(HttpStatusCode.OK);
            etag = approved.Headers.ETag!.Tag;
        }

        return (id, etag);
    }

    private async Task<HttpResponseMessage> PatchSupplierAsync(Guid supplierId, string name, string? ifMatch, string? code = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/manufacturing/suppliers/{supplierId}")
        {
            Content = JsonContent.Create(new { code = code ?? supplierCodes[supplierId], name, active = true })
        };
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private async Task<HttpResponseMessage> RecordInspectionAsync(Guid lotId, string status, decimal moisture)
    {
        var response = await client.PostAsJsonAsync("/api/v1/manufacturing/quality-inspections", new
        {
            lotId, tenantKey = ConcurrencyTenant, status, moisturePercent = moisture, inspector = "qc-soft-delete",
            results = new[] { new { testCode = "MOISTURE", testName = "Moisture", measuredValue = moisture, uom = "%", result = "Pass", lowerLimit = 0m, upperLimit = 15m } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return response;
    }

    private async Task<Guid> SingleResultIdAsync(Guid inspectionId)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await SetTenantAsync(db);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM manufacturing_quality_test_results WHERE quality_inspection_id = @id AND is_deleted IS NOT TRUE", db);
        command.Parameters.AddWithValue("id", inspectionId);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    private async Task<(bool IsDeleted, DateTime? DeletedAt, string? DeletedBy)?> ReadLifecycleAsync(string table, Guid id)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await SetTenantAsync(db);
        await using var command = new NpgsqlCommand($"SELECT coalesce(is_deleted, false), deleted_at, deleted_by FROM {table} WHERE id = @id", db);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;
        return (reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private async Task ExecuteTenantSqlAsync(string sql, Guid id)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await SetTenantAsync(db);
        await using var command = new NpgsqlCommand(sql, db);
        command.Parameters.AddWithValue("id", id);
        (await command.ExecuteNonQueryAsync()).Should().Be(1);
    }

    private async Task<long> CountAuditRowsAsync()
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await SetTenantAsync(db);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM manufacturing_audit_events WHERE tenant_key = @tenant", db);
        command.Parameters.AddWithValue("tenant", ConcurrencyTenant);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task SetTenantAsync(NpgsqlConnection db)
    {
        await using var tenant = new NpgsqlCommand($"SELECT set_config('app.tenant_key', '{ConcurrencyTenant}', false)", db);
        await tenant.ExecuteScalarAsync();
    }
}
