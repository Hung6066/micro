using System.Threading.Channels;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace His.Hope.IdentityService.Infrastructure.Services;

public class DatabaseAuditService : IAuditService
{
    private readonly ChannelWriter<PhiAuditEntry> _writer;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DatabaseAuditService> _logger;

    public DatabaseAuditService(
        Channel<PhiAuditEntry> channel,
        IServiceScopeFactory scopeFactory,
        ILogger<DatabaseAuditService> logger)
    {
        _writer = channel.Writer;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public void LogPhiAccess(PhiAuditEntry entry)
    {
        if (_writer.TryWrite(entry))
            return;

        try
        {
            // The synchronous audit contract cannot drop a PHI event when the
            // bounded channel is full. Block until the durable worker accepts
            // it; a closed channel fails closed and is surfaced to the request.
            _writer.WriteAsync(entry).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException)
        {
            _logger.LogWarning(
                "Audit channel is closed; audit event could not be queued for {ResourceType}/{ResourceId}",
                entry.ResourceType, entry.ResourceId);
            throw;
        }
    }

    public async Task LogPhiAccessAsync(PhiAuditEntry entry, CancellationToken ct = default)
    {
        await WriteAuditLogAsync(entry, ct);
    }

    private async Task WriteAuditLogAsync(PhiAuditEntry entry, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            // Column limits of audit_logs (IdentityDbContext): a long request path or
            // user agent must not make the insert fail and lose the audit record.
            UserId = Fit(entry.UserId, 100) ?? string.Empty,
            UserName = null,
            Action = Fit(entry.Action, 50) ?? string.Empty,
            ResourceType = Fit(entry.ResourceType, 100) ?? string.Empty,
            ResourceId = Fit(entry.ResourceId, 100),
            Details = Fit($"{entry.HttpMethod} {entry.Path}", 2000),
            IpAddress = Fit(entry.ClientIp, 50),
            UserAgent = Fit(entry.UserAgent, 500),
            Timestamp = entry.Timestamp
        });

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Cuts a value to the column length; a cut value ends with "…" so it is visibly shortened.</summary>
    internal static string? Fit(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");
}
