using System.Security.Cryptography;
using System.Text;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Application.Pricing;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>One company the backfill creates or reuses, and who joins it.</summary>
public sealed record BackfillGroup(
    string MatchedBy,
    string Key,
    Guid? ExistingOrganizationId,
    string Code,
    string LegalName,
    string TaxCode,
    string Status,
    string PriceTier,
    IReadOnlyList<string> PriceTiersOfMembers,
    IReadOnlyList<string> UserIds,
    string AdminUserId);

/// <summary>What a backfill run did (or, for a dry run, would do).</summary>
public sealed record BackfillReport(
    bool DryRun,
    int ProfilesScanned,
    int RetailProfiles,
    int AlreadyMembers,
    IReadOnlyList<BackfillGroup> Groups,
    int OrdersAssigned,
    int RfqsAssigned)
{
    /// <summary>Groups whose company tier is above what some member had: confirm before switching the flag on.</summary>
    public IReadOnlyList<BackfillGroup> TierRaised =>
        Groups.Where(group => group.PriceTiersOfMembers.Any(tier => TierRank(tier) < TierRank(group.PriceTier))).ToArray();

    /// <summary>Companies matched by name only: an operator checks and activates them.</summary>
    public IReadOnlyList<BackfillGroup> NeedsReview => Groups.Where(group => group.MatchedBy == "name").ToArray();

    internal static int TierRank(string tier) => tier switch { "distributor" => 2, "wholesale" => 1, _ => 0 };
}

/// <summary>
/// Step 2 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md: turns the existing per-person buyer
/// profiles into companies. Rules:
/// <list type="bullet">
/// <item>Same tax code (MST/CCCD, a branch suffix -NNN makes its own company) → one company, active when the
///   profile has a company address (it becomes the billing address), otherwise pending.</item>
/// <item>No tax code but a company name → grouped by normalised name, always pending (an operator confirms).</item>
/// <item>Neither → a retail (personal) buyer: no company.</item>
/// <item>Company price tier = highest tier among its members (reported in <see cref="BackfillReport.TierRaised"/>).</item>
/// <item>First member (oldest profile) → admin, the others → purchaser.</item>
/// <item>Orders and RFQs of a person who is in exactly one company get that company.</item>
/// </list>
/// Re-running is safe: people already in a company are skipped and existing companies are reused.
/// </summary>
public sealed class CommerceOrganizationBackfill(
    IDbContextFactory<CommerceDbContext> dbFactory,
    ICommerceOrganizationPersistence organizations,
    CommercePricingPolicy pricing)
{
    public async Task<BackfillReport> RunAsync(string tenantKey, bool dryRun, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var profiles = await db.Profiles.AsNoTracking().Where(x => x.TenantKey == tenantKey).OrderBy(x => x.UpdatedAt).ThenBy(x => x.UserId).ToListAsync(cancellationToken);
        var members = await db.BuyerMembers.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Status != BuyerMemberStatuses.Removed)
            .Select(x => x.UserId).Distinct().ToListAsync(cancellationToken);
        var alreadyMembers = members.ToHashSet(StringComparer.Ordinal);
        var existing = await db.BuyerOrganizations.AsNoTracking().Where(x => x.TenantKey == tenantKey).ToListAsync(cancellationToken);

        var retail = 0;
        var pending = profiles.Where(profile => !alreadyMembers.Contains(profile.UserId)).ToList();
        var groups = new List<BackfillGroup>();
        foreach (var bucket in pending
                     .Select(profile => (Profile: profile, Match: MatchKey(profile)))
                     .Where(item => { if (item.Match is null) { retail++; return false; } return true; })
                     .GroupBy(item => item.Match!.Value))
        {
            var people = bucket.Select(item => item.Profile).ToList();
            var (matchedBy, key) = bucket.Key;
            var reuse = matchedBy == "taxCode"
                ? existing.FirstOrDefault(x => x.TaxCode == key)
                : existing.FirstOrDefault(x => x.TaxCode == "" && BuyerOrganizationRules.NormalizeCompanyName(x.LegalName) == key);
            var tiers = people.Select(p => p.PriceTier).ToArray();
            var tier = tiers.OrderByDescending(BackfillReport.TierRank).First();
            var legalName = people.Select(p => p.CompanyName.Trim()).Where(name => name.Length > 0)
                .GroupBy(name => name).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? key;
            var hasAddress = people.Any(p => p.CompanyAddress.Trim().Length > 0);
            groups.Add(new BackfillGroup(
                matchedBy,
                key,
                reuse?.Id,
                reuse?.Code ?? (matchedBy == "taxCode" ? key : "KH-" + ShortHash(key)),
                reuse?.LegalName ?? (legalName.Length > 300 ? legalName[..300] : legalName),
                matchedBy == "taxCode" ? key : "",
                reuse?.Status ?? (matchedBy == "taxCode" && hasAddress ? BuyerOrganizationStatuses.Active : BuyerOrganizationStatuses.Pending),
                reuse?.PriceTier ?? tier,
                tiers,
                people.Select(p => p.UserId).ToArray(),
                people[0].UserId));
        }

        if (dryRun)
            return new BackfillReport(true, profiles.Count, retail, alreadyMembers.Count, groups, 0, 0);

        var byUser = profiles.ToDictionary(p => p.UserId, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var organizationId = group.ExistingOrganizationId;
            if (organizationId is null)
            {
                var created = await organizations.CreateAsync(new BuyerOrganizationSnapshot(
                    Guid.Empty, tenantKey, group.Code, group.LegalName, group.TaxCode, BuyerOrganizationStatuses.Pending, group.PriceTier,
                    BuyerPaymentTerms.Prepaid, null, pricing.Currency, null, null, group.MatchedBy == "taxCode" ? group.TaxCode : "",
                    default, default), cancellationToken)
                    ?? throw new InvalidOperationException($"backfill_duplicate_company:{group.Code}");
                organizationId = created.Id;
                var address = group.UserIds.Select(id => byUser[id].CompanyAddress.Trim()).FirstOrDefault(line => line.Length > 0);
                if (address is not null)
                    await organizations.UpsertAddressAsync(new BuyerAddressSnapshot(
                        Guid.Empty, tenantKey, created.Id, BuyerAddressKinds.Billing, "Trụ sở", "", "", address.Length > 300 ? address[..300] : address, "", "", true, true),
                        cancellationToken);
                if (group.Status == BuyerOrganizationStatuses.Active)
                    await organizations.SetStatusAsync(created.Id, tenantKey, BuyerOrganizationStatuses.Active, cancellationToken);
            }

            // A company without members (new, or created by an operator) gets its first person as admin.
            var needsAdmin = (await organizations.ListMembersAsync(organizationId.Value, tenantKey, cancellationToken)).Count == 0;
            foreach (var userId in group.UserIds)
                await organizations.UpsertMemberAsync(organizationId.Value, tenantKey, userId,
                    needsAdmin && userId == group.AdminUserId ? BuyerMemberRoles.Admin : BuyerMemberRoles.Purchaser,
                    null, cancellationToken);
        }

        var (orders, rfqs) = await AssignHistoryAsync(db, tenantKey, cancellationToken);
        return new BackfillReport(false, profiles.Count, retail, alreadyMembers.Count, groups, orders, rfqs);
    }

    /// <summary>Gives old orders and RFQs the company of their buyer, when that buyer is in exactly one company.</summary>
    private static async Task<(int Orders, int Rfqs)> AssignHistoryAsync(CommerceDbContext db, string tenantKey, CancellationToken cancellationToken)
    {
        // PostgreSQL has no min(uuid): group in memory (one row per membership, small).
        var memberships = await db.BuyerMembers.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Status == BuyerMemberStatuses.Active)
            .Select(x => new { x.UserId, x.OrganizationId })
            .ToListAsync(cancellationToken);
        var singles = memberships.GroupBy(x => x.UserId).Where(g => g.Count() == 1)
            .Select(g => new { UserId = g.Key, g.Single().OrganizationId }).ToList();
        var orders = 0;
        var rfqs = 0;
        foreach (var single in singles)
        {
            orders += await db.Orders.Where(x => x.TenantKey == tenantKey && x.BuyerUserId == single.UserId && x.OrganizationId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OrganizationId, single.OrganizationId), cancellationToken);
            rfqs += await db.Rfqs.Where(x => x.TenantKey == tenantKey && x.BuyerUserId == single.UserId && x.OrganizationId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OrganizationId, single.OrganizationId), cancellationToken);
        }
        return (orders, rfqs);
    }

    private static (string MatchedBy, string Key)? MatchKey(CommerceProfileEntity profile)
    {
        var taxCode = BuyerOrganizationRules.NormalizeTaxCode(profile.TaxCode);
        if (taxCode.Length > 0)
            return ("taxCode", taxCode);
        var name = BuyerOrganizationRules.NormalizeCompanyName(profile.CompanyName);
        return name.Length > 0 ? ("name", name) : null;
    }

    private static string ShortHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..10];
}
