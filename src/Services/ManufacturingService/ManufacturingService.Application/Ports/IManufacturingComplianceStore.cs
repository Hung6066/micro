using His.Hope.Contracts.Manufacturing;

namespace His.Hope.ManufacturingService.Application.Ports;

public interface IManufacturingComplianceStore
{
    Task<IReadOnlyList<SopArtifactDto>> GetSopArtifactsAsync(string tenantKey, string? artifactKey, string? status, int limit, CancellationToken cancellationToken);
    Task<(SopArtifactDto? Artifact, string? Error)> CreateSopArtifactAsync(CreateSopArtifactRequest request, string tenantKey, string actor, CancellationToken cancellationToken);
    Task<(SopArtifactDto? Artifact, string? Error)> ChangeSopArtifactStatusAsync(Guid artifactId, string tenantKey, string targetStatus, SopArtifactLifecycleRequest request, CancellationToken cancellationToken);
    Task<(SopArtifactAcknowledgmentDto? Acknowledgment, string? Error)> AcknowledgeSopArtifactAsync(Guid artifactId, string tenantKey, string actor, SopArtifactAcknowledgmentRequest request, CancellationToken cancellationToken);
    Task<(BusinessSignatureDto? Signature, string? Error)> CreateBusinessSignatureAsync(string tenantKey, string actor, CreateBusinessSignatureRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<BusinessSignatureDto>> GetBusinessSignaturesAsync(string tenantKey, string? entityType, Guid? entityId, int limit, CancellationToken cancellationToken);

    /// <summary>Stores the electronic signature of a GMP decision that has just succeeded (plan 2.1).</summary>
    Task<BusinessSignatureDto> RecordElectronicSignatureAsync(ElectronicSignatureRecord signature, CancellationToken cancellationToken);
}

/// <summary>
/// An electronic signature (21 CFR Part 11 §11.50): who signed (subject and name), when, what it means,
/// why (reason), how the signer authenticated (auth_time, amr) and the SHA-256 of the signed record.
/// </summary>
public sealed record ElectronicSignatureRecord(
    string TenantKey,
    string EntityType,
    Guid EntityId,
    string Action,
    string Meaning,
    string Reason,
    string SignerSubject,
    string SignerName,
    DateTimeOffset SignedAt,
    DateTimeOffset AuthenticatedAt,
    IReadOnlyList<string> AuthenticationMethods,
    string RecordHash);
