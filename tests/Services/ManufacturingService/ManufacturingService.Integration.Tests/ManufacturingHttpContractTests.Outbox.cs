using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Npgsql;
using Xunit;

/// <summary>
/// Plan 3.4: listing and requeuing outbox events the dispatcher gave up on. The outbox is a global
/// table, so the tenant boundary is the tenantKey in the event payload.
/// </summary>
public sealed partial class ManufacturingHttpContractTests
{
    [Fact]
    public async Task Failed_outbox_events_are_listed_and_requeued_only_for_the_callers_tenant()
    {
        var mineFirst = await InsertOutboxRowAsync("Failed", new { tenantKey = ConcurrencyTenant, eventId = Guid.NewGuid() }, "broker down");
        var mineSecond = await InsertOutboxRowAsync("Failed", new { TenantKey = ConcurrencyTenant, eventId = Guid.NewGuid() }, "broker down");
        var minePending = await InsertOutboxRowAsync("Pending", new { tenantKey = ConcurrencyTenant, eventId = Guid.NewGuid() }, null);
        var otherTenant = await InsertOutboxRowAsync("Failed", new { tenantKey = "another-tenant", eventId = Guid.NewGuid() }, "broker down");
        var noTenant = await InsertOutboxRowAsync("Failed", new { eventId = Guid.NewGuid() }, "broker down");
        var malformed = await InsertRawOutboxRowAsync("Failed", "not json", "broker down");

        var listed = await client.GetAsync("/api/v1/manufacturing/outbox/failed");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, await listed.Content.ReadAsStringAsync());
        var ids = (await ReadJson(listed)).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        ids.Should().Contain([mineFirst, mineSecond]);
        ids.Should().NotContain([minePending, otherTenant, noTenant, malformed]);
        (await ReadJson(listed)).EnumerateArray().First().TryGetProperty("content", out _).Should().BeFalse("the payload is not exposed");

        var selected = await client.PostAsJsonAsync("/api/v1/manufacturing/outbox/failed/requeue", new { ids = new[] { mineFirst, otherTenant } });
        selected.StatusCode.Should().Be(HttpStatusCode.OK, await selected.Content.ReadAsStringAsync());
        (await ReadJson(selected)).GetProperty("requeued").GetInt32().Should().Be(1, "another tenant's id is ignored");
        // The running dispatcher may already have claimed the requeued row; it must no longer be Failed.
        (await OutboxStateAsync(mineFirst)).Status.Should().BeOneOf("Pending", "Processing", "Completed");
        (await OutboxStateAsync(otherTenant)).Status.Should().Be("Failed");

        var all = await client.PostAsJsonAsync("/api/v1/manufacturing/outbox/failed/requeue", new { });
        all.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadJson(all)).GetProperty("requeued").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        (await OutboxStateAsync(mineSecond)).Status.Should().BeOneOf("Pending", "Processing", "Completed");
        (await OutboxStateAsync(otherTenant)).Status.Should().Be("Failed");
        (await OutboxStateAsync(noTenant)).Status.Should().Be("Failed");
        (await OutboxStateAsync(malformed)).Status.Should().Be("Failed");

        var tooMany = await client.PostAsJsonAsync("/api/v1/manufacturing/outbox/failed/requeue",
            new { ids = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() });
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await DeleteOutboxRowsAsync(mineFirst, mineSecond, minePending, otherTenant, noTenant, malformed);
    }

    private Task<Guid> InsertOutboxRowAsync(string status, object payload, string? error) =>
        InsertRawOutboxRowAsync(status, JsonSerializer.Serialize(payload), error);

    private async Task<Guid> InsertRawOutboxRowAsync(string status, string content, string? error)
    {
        var id = Guid.NewGuid();
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        // Far-future next_attempt_at keeps the running dispatcher away from the Pending row this test inserts.
        await using var command = new NpgsqlCommand(
            "INSERT INTO manufacturing_outbox_messages (id, type, content, occurred_on, status, error, retry_count, next_attempt_at) " +
            "VALUES (@id, 'Manufacturing.Test.v1', @content, now(), @status, @error, 10, now() + interval '1 day')", db);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("content", content);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return id;
    }

    private async Task<(string Status, int RetryCount, string? Error)> OutboxStateAsync(Guid id)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT status, retry_count, error FROM manufacturing_outbox_messages WHERE id = @id", db);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        return (reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private async Task DeleteOutboxRowsAsync(params Guid[] ids)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("DELETE FROM manufacturing_outbox_messages WHERE id = ANY(@ids)", db);
        command.Parameters.AddWithValue("ids", ids);
        await command.ExecuteNonQueryAsync();
    }
}
