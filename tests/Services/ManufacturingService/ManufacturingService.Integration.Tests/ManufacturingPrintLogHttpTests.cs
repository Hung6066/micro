using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using His.Hope.SharedKernel.Authorization;
using Microsoft.EntityFrameworkCore;
using Xunit;

/// <summary>
/// Plan 2.3 / 2.4: printing a list or the recall report to PDF (in the browser) is logged through
/// <c>POST /exports/{list}/print-log</c> and <c>POST /lots/{id}/recall-report/print-log</c>, which
/// write the same chained "Export" audit row as a CSV export, with <c>format = "print"</c>, under
/// the CSV export's permission.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class ManufacturingPrintLogHttpTests(ManufacturingListExportFixture fixture) : IClassFixture<ManufacturingListExportFixture>
{
    private const string Tenant = "print-log-tenant";
    private const string Base = "/api/v1/manufacturing";
    private static readonly string Inspect = HisHopePermissions.Manufacturing.QualityInspect;
    private static readonly string Inventory = HisHopePermissions.Manufacturing.InventoryManage;
    private static readonly string Procurement = HisHopePermissions.Manufacturing.ProcurementManage;
    private static readonly string Production = HisHopePermissions.Manufacturing.ProductionExecute;

    public static TheoryData<string, string> Lists() => new()
    {
        { "lots", Inventory },
        { "production-orders", Production },
        { "production-batches", Production },
        { "quality-inspections", Inspect },
        { "deviations", Inspect },
        { "capas", Inspect },
        { "purchase-orders", Procurement },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task Each_print_writes_a_chained_print_audit_row(string list, string permission)
    {
        var user = $"printer-{Guid.NewGuid():N}"[..20];
        var body = new { filters = new Dictionary<string, string?> { ["status"] = " Open ", ["q"] = "LOT-1", ["empty"] = "" }, rowCount = 5000, truncated = true };

        var response = await fixture.PostJsonAsync($"{Base}/exports/{list}/print-log", body, Tenant, user, permission);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        result.GetProperty("actor").GetString().Should().Be(user, "who printed comes from the sign-in");
        result.GetProperty("tenantKey").GetString().Should().Be(Tenant);
        result.GetProperty("list").GetString().Should().Be(list);
        result.GetProperty("format").GetString().Should().Be("print");
        result.GetProperty("rowCount").GetInt32().Should().Be(5000);
        result.GetProperty("recordedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));

        ManufacturingAuditEventEntity? row = null;
        await fixture.ExecuteAsync(Tenant, async db => row = await db.AuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Actor == user));
        row.Should().NotBeNull();
        row!.Id.Should().Be(result.GetProperty("auditEventId").GetGuid());
        row.Action.Should().Be("Export");
        row.EntityType.Should().Be("ManufacturingExport");
        row.Hash.Should().NotBeNullOrWhiteSpace("the print row is linked into the tenant's audit chain");
        using var details = JsonDocument.Parse(row.Details);
        details.RootElement.GetProperty("list").GetString().Should().Be(list);
        details.RootElement.GetProperty("format").GetString().Should().Be("print");
        details.RootElement.GetProperty("rows").GetInt32().Should().Be(5000);
        details.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
        var filters = details.RootElement.GetProperty("filters");
        filters.GetProperty("status").GetString().Should().Be("Open");
        filters.GetProperty("q").GetString().Should().Be("LOT-1");
        filters.TryGetProperty("empty", out _).Should().BeFalse("empty filters are left out");
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task Print_without_the_csv_permission_is_forbidden_and_leaves_no_row(string list, string permission)
    {
        var other = permission == Procurement ? Production : Procurement;
        var user = $"noprint-{Guid.NewGuid():N}"[..20];
        var body = new { rowCount = 1, truncated = false };

        (await fixture.PostJsonAsync($"{Base}/exports/{list}/print-log", body, Tenant, user, "none")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await fixture.PostJsonAsync($"{Base}/exports/{list}/print-log", body, Tenant, user, other)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await fixture.ExecuteAsync(Tenant, async db =>
            (await db.AuditEvents.AsNoTracking().AnyAsync(x => x.Actor == user)).Should().BeFalse());
    }

    [Fact]
    public async Task Lot_print_accepts_inventory_manage_or_quality_inspect()
    {
        var body = new { rowCount = 0, truncated = false };
        (await fixture.PostJsonAsync($"{Base}/exports/lots/print-log", body, Tenant, "kho", Inventory)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await fixture.PostJsonAsync($"{Base}/exports/lots/print-log", body, Tenant, "qc", Inspect)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await fixture.PostJsonAsync($"{Base}/exports/lots/print-log", body, Tenant, "sx", Production)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Recall_report_print_needs_quality_inspect_and_records_the_lot_from_the_route()
    {
        var lotId = Guid.NewGuid();
        var user = $"recall-{Guid.NewGuid():N}"[..20];
        var body = new { filters = new Dictionary<string, string?> { ["lotId"] = Guid.Empty.ToString(), ["lotCode"] = "LOT-R1" }, rowCount = 12, truncated = false };

        (await fixture.PostJsonAsync($"{Base}/lots/{lotId}/recall-report/print-log", body, Tenant, "kho", Inventory)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var response = await fixture.PostJsonAsync($"{Base}/lots/{lotId}/recall-report/print-log", body, Tenant, user, Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        ManufacturingAuditEventEntity? row = null;
        await fixture.ExecuteAsync(Tenant, async db => row = await db.AuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Actor == user));
        using var details = JsonDocument.Parse(row!.Details);
        details.RootElement.GetProperty("list").GetString().Should().Be("recall-report");
        details.RootElement.GetProperty("format").GetString().Should().Be("print");
        details.RootElement.GetProperty("rows").GetInt32().Should().Be(12);
        details.RootElement.GetProperty("filters").GetProperty("lotId").GetString().Should().Be(lotId.ToString(), "the route's lot wins over the body");
        details.RootElement.GetProperty("filters").GetProperty("lotCode").GetString().Should().Be("LOT-R1");
    }

    public static TheoryData<string> InvalidBodies() => new()
    {
        """{"rowCount":5001,"truncated":true}""",
        """{"rowCount":-1,"truncated":false}""",
        """{"rowCount":1,"truncated":false,"filters":{"bad name":"x"}}""",
        """{"rowCount":1,"truncated":false,"filters":{"status":"__201__"}}""".Replace("__201__", new string('x', 201)),
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Invalid_print_logs_are_rejected_without_a_row(string json)
    {
        var user = $"invalid-{Guid.NewGuid():N}"[..20];
        var response = await fixture.PostJsonAsync($"{Base}/exports/capas/print-log", JsonDocument.Parse(json).RootElement, Tenant, user, Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("print_log_invalid");
        await fixture.ExecuteAsync(Tenant, async db =>
            (await db.AuditEvents.AsNoTracking().AnyAsync(x => x.Actor == user)).Should().BeFalse());
    }
}
