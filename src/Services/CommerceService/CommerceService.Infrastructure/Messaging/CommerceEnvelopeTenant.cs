using System.Text;
using His.Hope.Contracts.Messaging;

namespace His.Hope.CommerceService.Infrastructure.Messaging;

/// <summary>A message failed the envelope tenant check and must be dead-lettered.</summary>
public sealed class CommerceEventTenantException(string reason) : InvalidOperationException(reason);

/// <summary>
/// ADR 019 section 6: a consumer takes the tenant from the transport envelope
/// (<see cref="IntegrationEventTransportHeaders.TenantKey"/>, stamped by the producer's outbox
/// dispatcher), never from the business payload alone. A message without it, or whose payload
/// names another tenant, is rejected so the consumer dead-letters it.
/// </summary>
public static class CommerceEnvelopeTenant
{
    public static string Resolve(IDictionary<string, object>? headers, string? payloadTenant)
    {
        var envelopeTenant = headers is not null &&
                             headers.TryGetValue(IntegrationEventTransportHeaders.TenantKey, out var value)
            ? value switch
            {
                string text => text,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                _ => value?.ToString()
            }
            : null;
        if (string.IsNullOrWhiteSpace(envelopeTenant))
            throw new CommerceEventTenantException("event_missing_tenant");
        envelopeTenant = envelopeTenant.Trim();

        if (!string.Equals(payloadTenant?.Trim(), envelopeTenant, StringComparison.Ordinal))
            throw new CommerceEventTenantException("event_tenant_mismatch");

        return envelopeTenant;
    }
}
