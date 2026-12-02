using System.Text.Json;
using FluentAssertions;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Infrastructure.Audit;
using Xunit;

namespace His.Hope.IdentityService.Infrastructure.Tests;

public sealed class AuditDeadLetterQueueTests
{
    private static readonly PhiAuditEntry Entry = new()
    {
        UserId = "user-1",
        ResourceType = "Patient",
        ResourceId = "patient-1",
        Action = "READ",
        HttpMethod = "GET",
        Path = "/api/patients/patient-1",
        UserAgent = new string('a', 600),
        Timestamp = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc)
    };

    [Fact]
    public void Envelope_round_trips_the_entry_and_its_audit_id()
    {
        var id = Guid.NewGuid();

        var json = AuditDeadLetterQueue.Serialize(Entry, id);

        AuditDeadLetterQueue.TryParse(json, out var parsed, out var parsedId).Should().BeTrue();
        parsedId.Should().Be(id);
        parsed.Should().Be(Entry);
    }

    [Fact]
    public void Envelope_is_still_a_plain_entry_for_the_legacy_replay_loop()
    {
        var json = AuditDeadLetterQueue.Serialize(Entry, Guid.NewGuid());

        JsonSerializer.Deserialize<PhiAuditEntry>(json).Should().Be(Entry);
    }

    [Fact]
    public void Legacy_items_get_a_stable_id_from_their_exact_json()
    {
        var legacy = JsonSerializer.Serialize(Entry);

        AuditDeadLetterQueue.TryParse(legacy, out _, out var first).Should().BeTrue();
        AuditDeadLetterQueue.TryParse(legacy, out _, out var second).Should().BeTrue();
        AuditDeadLetterQueue.TryParse(JsonSerializer.Serialize(Entry with { ResourceId = "other" }), out _, out var other).Should().BeTrue();

        first.Should().Be(second).And.NotBe(Guid.Empty);
        other.Should().NotBe(first);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"UserId\":\"u\"}")]
    public void Unreadable_items_are_rejected(string? json)
    {
        AuditDeadLetterQueue.TryParse(json, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Mapping_applies_the_audit_log_column_limits()
    {
        var id = Guid.NewGuid();

        var row = AuditDeadLetterQueue.ToAuditLog(Entry, id);

        row.Id.Should().Be(id);
        row.Details.Should().Be("GET /api/patients/patient-1");
        row.UserAgent.Should().HaveLength(500).And.EndWith("…");
        row.Timestamp.Should().Be(Entry.Timestamp);
    }

    [Fact]
    public void Retained_keys_cover_today_and_the_previous_days()
    {
        var keys = AuditDeadLetterQueue.RetainedKeys(new DateTime(2026, 12, 2, 23, 59, 0, DateTimeKind.Utc), 3);

        keys.Should().Equal("his_hope:audit_dlq:2026-12-02", "his_hope:audit_dlq:2026-12-01", "his_hope:audit_dlq:2026-11-30");
        AuditDeadLetterQueue.RetainedKeys(DateTime.UtcNow).Should().HaveCount(AuditDeadLetterQueue.DefaultRetentionDays);
    }

    [Theory]
    [InlineData(null, AuditDeadLetterReplayMode.Legacy)]
    [InlineData("", AuditDeadLetterReplayMode.Legacy)]
    [InlineData("worker", AuditDeadLetterReplayMode.Worker)]
    [InlineData("Off", AuditDeadLetterReplayMode.Off)]
    public void Replay_mode_defaults_to_legacy(string? value, AuditDeadLetterReplayMode expected)
    {
        AuditDeadLetterQueue.ResolveReplayMode(value).Should().Be(expected);
    }

    [Fact]
    public void Unknown_replay_mode_fails_fast()
    {
        var act = () => AuditDeadLetterQueue.ResolveReplayMode("sometimes");

        act.Should().Throw<InvalidOperationException>();
    }
}
