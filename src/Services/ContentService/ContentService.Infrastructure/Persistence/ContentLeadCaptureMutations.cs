using His.Hope.ContentService.Application;
using His.Hope.ContentService.Domain;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.ContentService.Infrastructure;

public sealed partial class PostgresContentStore
{
    public PartnershipInquiryDto CreateInquiry(string tenantKey, CreatePartnershipInquiryRequest request)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        var entity = new ContentPartnershipInquiryEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = tenantKey,
            CompanyName = request.CompanyName.Trim(),
            ContactName = request.ContactName.Trim(),
            Email = request.Email.Trim(),
            Phone = request.Phone.Trim(),
            PartnershipType = request.PartnershipType.Trim(),
            Message = request.Message.Trim(),
            Status = ContentInquiryStatuses.New,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.PartnershipInquiries.Add(entity);
        db.SaveChanges();
        return ToInquiryDto(entity);
    }

    public IReadOnlyList<PartnershipInquiryDto> ListInquiries(string tenantKey)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        return db.PartnershipInquiries.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey)
            .OrderByDescending(x => x.CreatedAt)
            .ToList()
            .Select(ToInquiryDto)
            .ToArray();
    }

    public PartnershipInquiryDto? UpdateInquiryStatus(Guid id, string tenantKey, string status)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        var entity = db.PartnershipInquiries.FirstOrDefault(x => x.Id == id && x.TenantKey == tenantKey);
        if (entity is null) return null;
        var normalized = status.Trim().ToLowerInvariant();
        if (!ContentInquiryStatuses.IsValid(normalized)) return null;
        entity.Status = normalized;
        db.SaveChanges();
        return ToInquiryDto(entity);
    }

    public MediaAssetDto RegisterMedia(string tenantKey, string fileName, string contentType, string publicUrl, long sizeBytes)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        var entity = new ContentMediaAssetEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = tenantKey,
            FileName = fileName,
            ContentType = contentType,
            PublicUrl = publicUrl,
            SizeBytes = sizeBytes,
            UploadedAt = DateTimeOffset.UtcNow,
        };
        db.MediaAssets.Add(entity);
        db.SaveChanges();
        return ToMediaDto(entity);
    }

    public IReadOnlyList<MediaAssetDto> ListMedia(string tenantKey)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        return db.MediaAssets.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey)
            .OrderByDescending(x => x.UploadedAt)
            .ToList()
            .Select(ToMediaDto)
            .ToArray();
    }

    public NewsletterSubscriptionDto SubscribeNewsletter(string tenantKey, string email)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        var normalized = email.Trim().ToLowerInvariant();
        var existing = db.NewsletterSubscriptions.FirstOrDefault(x => x.TenantKey == tenantKey && x.Email == normalized);
        if (existing is not null)
            return new NewsletterSubscriptionDto(existing.Id, existing.TenantKey, existing.Email, existing.SubscribedAt);
        // A row soft-deleted before unsubscribing deleted for real would still hold the unique (tenant, e-mail) key.
        db.NewsletterSubscriptions.IgnoreQueryFilters()
            .Where(x => x.TenantKey == tenantKey && x.Email == normalized)
            .ExecuteDelete();

        var entity = new ContentNewsletterSubscriptionEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = tenantKey,
            Email = normalized,
            SubscribedAt = DateTimeOffset.UtcNow,
        };
        db.NewsletterSubscriptions.Add(entity);
        db.SaveChanges();
        return new NewsletterSubscriptionDto(entity.Id, entity.TenantKey, entity.Email, entity.SubscribedAt);
    }

    /// <summary>
    /// Removes the e-mail from the tenant's newsletter list (consent withdrawn: the address is not
    /// kept). Idempotent: an address that is not subscribed is a no-op. Callers must not reveal
    /// which case happened.
    /// </summary>
    public void UnsubscribeNewsletter(string tenantKey, string email)
    {
        tenantKey = ContentTenantGuard.Require(tenantKey);
        using var db = dbFactory.CreateDbContext();
        var normalized = email.Trim().ToLowerInvariant();
        // Deleted for real (the privacy policy promises it): Remove() would only soft-delete, keep the address and
        // block a later re-subscription on the unique (tenant, e-mail) index.
        db.NewsletterSubscriptions.IgnoreQueryFilters()
            .Where(x => x.TenantKey == tenantKey && x.Email == normalized)
            .ExecuteDelete();
    }
}
