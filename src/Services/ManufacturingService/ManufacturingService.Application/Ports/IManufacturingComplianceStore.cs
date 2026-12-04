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

    /// <summary>
    /// Phase 1 of an electronic signature (plan 2.1): stores the attempt as <see cref="ElectronicSignatureStatus.Pending"/>
    /// before the decision runs, so who signed, what it means and why is on record whatever happens next.
    /// </summary>
    Task<BusinessSignatureDto> BeginElectronicSignatureAsync(ElectronicSignatureRecord signature, CancellationToken cancellationToken);

    /// <summary>
    /// Phase 2 after the decision succeeded: Pending becomes <see cref="ElectronicSignatureStatus.Signed"/> with the
    /// SHA-256 of the record's state. Returns null when the row is not Pending (already finalized).
    /// </summary>
    Task<BusinessSignatureDto?> CompleteElectronicSignatureAsync(Guid signatureId, string tenantKey, string recordHash, CancellationToken cancellationToken);

    /// <summary>Phase 2 after the decision failed: Pending becomes <see cref="ElectronicSignatureStatus.Abandoned"/> (kept as evidence of the attempt).</summary>
    Task<BusinessSignatureDto?> AbandonElectronicSignatureAsync(Guid signatureId, string tenantKey, CancellationToken cancellationToken);
}

/// <summary>Lifecycle of an electronic signature row (plan 2.1). Manual business signatures are always Signed.</summary>
public static class ElectronicSignatureStatus
{
    /// <summary>Stored before the decision ran; the decision's outcome is not yet recorded.</summary>
    public const string Pending = "Pending";
    /// <summary>The decision succeeded and the record hash is bound to the signature.</summary>
    public const string Signed = "Signed";
    /// <summary>The decision failed or threw; the attempt is kept as audit evidence and signs nothing.</summary>
    public const string Abandoned = "Abandoned";
}

/// <summary>
/// An electronic signature (21 CFR Part 11 §11.50): who signed (subject and name), when, what it means,
/// why (reason) and how the signer authenticated (auth_time, amr). The SHA-256 of the signed record is
/// added when the decision succeeded (<see cref="IManufacturingComplianceStore.CompleteElectronicSignatureAsync"/>).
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
    IReadOnlyList<string> AuthenticationMethods);
