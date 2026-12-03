using System.Security.Cryptography;
using System.Text;
using His.Hope.Contracts.Manufacturing;
using His.Hope.ManufacturingService.Application.Ports;
using Microsoft.EntityFrameworkCore;

public sealed partial class PostgresManufacturingStore : IManufacturingComplianceStore
{
    public async Task<IReadOnlyList<SopArtifactDto>> GetSopArtifactsAsync(string tenantKey, string? artifactKey, string? status, int limit, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.SopArtifacts.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(artifactKey)) query = query.Where(x => x.ArtifactKey == artifactKey);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
        return (await query.OrderByDescending(x => x.Version).ThenByDescending(x => x.CreatedAt).Take(Math.Clamp(limit, 1, 200)).ToListAsync(cancellationToken)).Select(ToDto).ToList();
    }

    public async Task<(SopArtifactDto? Artifact, string? Error)> CreateSopArtifactAsync(CreateSopArtifactRequest request, string tenantKey, string actor, CancellationToken cancellationToken)
    {
        var key = request.ArtifactKey.Trim();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content) || request.Version <= 0)
            return (null, "invalid_sop_artifact");
        if (request.Status is not (ManufacturingStatusCodes.Draft or ManufacturingStatusCodes.Submitted)) return (null, "invalid_sop_artifact_status");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (await db.SopArtifacts.AnyAsync(x => x.TenantKey == tenantKey && x.ArtifactKey == key && x.Version == request.Version, cancellationToken)) return (null, "sop_artifact_version_exists");
        var entity = new ManufacturingSopArtifactEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, ArtifactKey = key, Title = request.Title.Trim(), Version = request.Version,
            Content = request.Content, ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? "text/markdown" : request.ContentType.Trim(),
            Status = request.Status, Checksum = Checksum(request.Content), EffectiveFrom = request.EffectiveFrom, EffectiveTo = request.EffectiveTo,
            CreatedBy = string.IsNullOrWhiteSpace(request.CreatedBy) ? actor : request.CreatedBy.Trim(), CreatedAt = DateTimeOffset.UtcNow
        };
        db.SopArtifacts.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return (ToDto(entity), null);
    }

    public async Task<(SopArtifactDto? Artifact, string? Error)> ChangeSopArtifactStatusAsync(Guid artifactId, string tenantKey, string targetStatus, SopArtifactLifecycleRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Actor)) return (null, "invalid_sop_artifact_actor");
        if (targetStatus is not (ManufacturingStatusCodes.Approved or "Retired")) return (null, "invalid_sop_artifact_transition");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.SopArtifacts.SingleOrDefaultAsync(x => x.Id == artifactId && x.TenantKey == tenantKey, cancellationToken);
        if (entity is null) return (null, "sop_artifact_not_found");
        if (targetStatus == ManufacturingStatusCodes.Approved && entity.Status != ManufacturingStatusCodes.Submitted) return (null, "invalid_sop_artifact_transition");
        if (targetStatus == "Retired" && entity.Status != ManufacturingStatusCodes.Approved) return (null, "invalid_sop_artifact_transition");
        entity.Status = targetStatus;
        entity.EffectiveFrom = request.EffectiveFrom ?? entity.EffectiveFrom;
        entity.EffectiveTo = request.EffectiveTo ?? entity.EffectiveTo;
        if (targetStatus == ManufacturingStatusCodes.Approved) { entity.ApprovedBy = request.Actor.Trim(); entity.ApprovedAt = DateTimeOffset.UtcNow; }
        await db.SaveChangesAsync(cancellationToken);
        return (ToDto(entity), null);
    }

    public async Task<(SopArtifactAcknowledgmentDto? Acknowledgment, string? Error)> AcknowledgeSopArtifactAsync(Guid artifactId, string tenantKey, string actor, SopArtifactAcknowledgmentRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor)) return (null, "invalid_sop_artifact_actor");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var artifact = await db.SopArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == artifactId && x.TenantKey == tenantKey && x.Status == ManufacturingStatusCodes.Approved, cancellationToken);
        if (artifact is null) return (null, "sop_artifact_not_found_or_not_approved");
        var normalizedActor = actor.Trim();
        if (await db.SopArtifactAcknowledgments.AnyAsync(x => x.SopArtifactId == artifactId && x.TenantKey == tenantKey && x.Actor == normalizedActor, cancellationToken)) return (null, "sop_artifact_already_acknowledged");
        var entity = new ManufacturingSopArtifactAcknowledgmentEntity { Id = Guid.NewGuid(), SopArtifactId = artifactId, TenantKey = tenantKey, Actor = normalizedActor, Notes = request.Notes?.Trim(), AcknowledgedAt = DateTimeOffset.UtcNow };
        db.SopArtifactAcknowledgments.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return (new SopArtifactAcknowledgmentDto(entity.Id, entity.SopArtifactId, entity.TenantKey, entity.Actor, entity.Notes, entity.AcknowledgedAt), null);
    }

    public async Task<(BusinessSignatureDto? Signature, string? Error)> CreateBusinessSignatureAsync(string tenantKey, string actor, CreateBusinessSignatureRequest request, CancellationToken cancellationToken)
    {
        if (request.EntityId == Guid.Empty || string.IsNullOrWhiteSpace(request.EntityType) || string.IsNullOrWhiteSpace(request.Action) || string.IsNullOrWhiteSpace(request.Reason))
            return (null, ManufacturingErrorCodes.InvalidBusinessSignature);
        if (request.SignatureMethod is not ("AuthenticatedSession" or "Mfa" or "Passkey")) return (null, "invalid_signature_method");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var normalizedActor = actor.Trim();
        var normalizedType = request.EntityType.Trim();
        var normalizedAction = request.Action.Trim();
        if (await db.BusinessSignatures.AnyAsync(x => x.TenantKey == tenantKey && x.EntityType == normalizedType && x.EntityId == request.EntityId && x.Action == normalizedAction && x.Actor == normalizedActor, cancellationToken))
            return (null, ManufacturingErrorCodes.BusinessSignatureAlreadyExists);
        var signedAt = DateTimeOffset.UtcNow;
        var hash = Checksum($"{tenantKey}|{normalizedType}|{request.EntityId:D}|{normalizedAction}|{normalizedActor}|{signedAt:O}|{request.Reason.Trim()}");
        var entity = new ManufacturingBusinessSignatureEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, EntityType = normalizedType, EntityId = request.EntityId, Action = normalizedAction,
            Reason = request.Reason.Trim(), EvidenceReference = request.EvidenceReference?.Trim(), Actor = normalizedActor,
            SignatureMethod = request.SignatureMethod, SignatureHash = hash, SignedAt = signedAt
        };
        db.BusinessSignatures.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return (ToDto(entity), null);
    }

    public async Task<IReadOnlyList<BusinessSignatureDto>> GetBusinessSignaturesAsync(string tenantKey, string? entityType, Guid? entityId, int limit, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.BusinessSignatures.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(x => x.EntityType == entityType);
        if (entityId.HasValue) query = query.Where(x => x.EntityId == entityId.Value);
        return (await query.OrderByDescending(x => x.SignedAt).Take(Math.Clamp(limit, 1, 200)).ToListAsync(cancellationToken)).Select(ToDto).ToList();
    }

    public async Task<BusinessSignatureDto> RecordElectronicSignatureAsync(ElectronicSignatureRecord signature, CancellationToken cancellationToken)
    {
        var methods = signature.AuthenticationMethods
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var amr = Truncate(string.Join(',', methods), 200);
        var actor = Truncate(signature.SignerName.Trim(), 200);
        var subject = Truncate(signature.SignerSubject.Trim(), 200);
        var reason = signature.Reason.Trim();
        // The signature hash binds the signer, the meaning, the reason and the time to the record hash
        // (21 CFR Part 11 §11.70): changing any of them, or the signed record, breaks the link.
        var hash = Checksum(string.Join('|',
            signature.TenantKey, signature.EntityType, signature.EntityId.ToString("D"), signature.Action, signature.Meaning,
            subject, actor, signature.SignedAt.ToString("O"), signature.AuthenticatedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            amr, reason, signature.RecordHash));
        var entity = new ManufacturingBusinessSignatureEntity
        {
            Id = Guid.NewGuid(), TenantKey = signature.TenantKey, EntityType = signature.EntityType, EntityId = signature.EntityId,
            Action = signature.Action, Meaning = signature.Meaning, Reason = reason, Actor = actor, SignerSubject = subject,
            SignatureMethod = SignatureMethodOf(methods), AuthenticationMethods = amr, AuthenticatedAt = signature.AuthenticatedAt,
            RecordHash = signature.RecordHash, SignatureHash = hash, SignedAt = signature.SignedAt
        };
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.BusinessSignatures.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    /// <summary>The strongest factor of the session, in the vocabulary of POST /business-signatures.</summary>
    private static string SignatureMethodOf(IReadOnlyCollection<string> amr)
    {
        if (amr.Any(value => PasskeyMethods.Contains(value, StringComparer.OrdinalIgnoreCase))) return "Passkey";
        if (amr.Any(value => SecondFactorMethods.Contains(value, StringComparer.OrdinalIgnoreCase))) return "Mfa";
        return "AuthenticatedSession";
    }

    private static readonly string[] PasskeyMethods = ["passkey", "webauthn", "hwk"];
    private static readonly string[] SecondFactorMethods = ["mfa", "otp", "totp", "device_approval", "sms"];

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
    private static string Checksum(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static SopArtifactDto ToDto(ManufacturingSopArtifactEntity x) => new(x.Id, x.TenantKey, x.ArtifactKey, x.Title, x.Version, x.Content, x.ContentType, x.Status, x.Checksum, x.EffectiveFrom, x.EffectiveTo, x.ApprovedBy, x.ApprovedAt, x.CreatedBy, x.CreatedAt);
    private static BusinessSignatureDto ToDto(ManufacturingBusinessSignatureEntity x) => new(
        x.Id, x.TenantKey, x.EntityType, x.EntityId, x.Action, x.Reason, x.EvidenceReference, x.Actor, x.SignatureMethod, x.SignatureHash, x.SignedAt,
        x.Meaning, x.SignerSubject, x.AuthenticatedAt, x.AuthenticationMethods, x.RecordHash);
}

public sealed class ManufacturingSopArtifactEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string ArtifactKey { get; set; } = "";
    public string Title { get; set; } = "";
    public int Version { get; set; }
    public string Content { get; set; } = "";
    public string ContentType { get; set; } = "text/markdown";
    public string Status { get; set; } = ManufacturingStatusCodes.Draft;
    public string Checksum { get; set; } = "";
    public DateTimeOffset? EffectiveFrom { get; set; }
    public DateTimeOffset? EffectiveTo { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ManufacturingBusinessSignatureEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? EvidenceReference { get; set; }
    public string Actor { get; set; } = "";
    public string SignatureMethod { get; set; } = "AuthenticatedSession";
    public string SignatureHash { get; set; } = "";
    public DateTimeOffset SignedAt { get; set; }

    // Plan 2.1 electronic signatures (21 CFR Part 11 §11.50): set when a GMP decision route was signed.
    // Null on signatures recorded through POST /business-signatures.

    /// <summary>The meaning of the signature, e.g. "Released" or "Approved".</summary>
    public string? Meaning { get; set; }
    /// <summary>The signer's subject (sub claim); <see cref="Actor"/> holds the signer's name.</summary>
    public string? SignerSubject { get; set; }
    /// <summary>When the signer last authenticated interactively (auth_time of the session).</summary>
    public DateTimeOffset? AuthenticatedAt { get; set; }
    /// <summary>The amr values of the session, comma-separated (e.g. "pwd,mfa").</summary>
    public string? AuthenticationMethods { get; set; }
    /// <summary>SHA-256 of the signed record's state after the change (the response body of the decision).</summary>
    public string? RecordHash { get; set; }
}

public sealed class ManufacturingSopArtifactAcknowledgmentEntity
{
    public Guid Id { get; set; }
    public Guid SopArtifactId { get; set; }
    public string TenantKey { get; set; } = "";
    public string Actor { get; set; } = "";
    public string? Notes { get; set; }
    public DateTimeOffset AcknowledgedAt { get; set; }
}
