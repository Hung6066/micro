using System.Security.Cryptography;
using System.Text;
using His.Hope.CommerceService.Application.Organizations;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public sealed record BankStatementLineResult(
    int Line,
    string Status,
    string Rule,
    Guid? OrganizationId,
    string? OrganizationName,
    Guid? OrderId,
    decimal Amount,
    string Reference,
    Guid? EntryId);

public sealed record BankStatementImportReport(
    bool DryRun,
    int Matched,
    int Recorded,
    int AlreadyRecorded,
    int Unmatched,
    int Ambiguous,
    int Skipped,
    IReadOnlyList<BankStatementLineResult> Lines);

/// <summary>
/// Bank statement → payments in the receivables ledger. Each credit line is matched to a buyer company
/// (<see cref="CommerceBankStatementMatcher"/>); a dry run only reports, a real run records a payment (source "bank")
/// per matched line. The bank reference makes each line idempotent, so importing the same file twice records nothing
/// new. Lines that match no company, or several, are returned for the operator to record by hand.
/// </summary>
public sealed class CommerceBankStatementImport(IDbContextFactory<CommerceDbContext> dbFactory, CommerceReceivablesStore receivables)
{
    public const string Source = "bank";
    public const int MaxLines = 2000;

    public async Task<BankStatementImportReport> ImportAsync(string tenantKey, IReadOnlyList<BankStatementLine> lines, bool dryRun, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var companies = await db.BuyerOrganizations.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Status != BuyerOrganizationStatuses.Closed)
            .Select(x => new { x.Id, x.Code, x.TaxCode, x.ErpCustomerCode, x.LegalName })
            .ToListAsync(cancellationToken);
        var matchCompanies = companies.Select(x => new BankMatchCompany(x.Id, x.Code, x.TaxCode, x.ErpCustomerCode)).ToArray();
        var names = companies.ToDictionary(x => x.Id, x => x.LegalName);
        // Company orders of the last two years are enough to resolve an order code on a transfer.
        var since = DateTimeOffset.UtcNow.AddYears(-2);
        var orders = await db.Orders.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.OrganizationId != null && x.CreatedAt >= since)
            .Select(x => new BankMatchOrder(x.Id, x.OrganizationId!.Value))
            .ToListAsync(cancellationToken);

        var results = new List<BankStatementLineResult>(lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var match = CommerceBankStatementMatcher.Match(line, matchCompanies, orders);
            var reference = ReferenceFor(line);
            Guid? entryId = null;
            var status = match.Status;
            if (!dryRun && match.Status == BankMatchStatuses.Matched && match.OrganizationId is { } organizationId)
            {
                var existed = await db.ReceivableEntries.AsNoTracking().AnyAsync(
                    x => x.TenantKey == tenantKey && x.Source == Source && x.Kind == CommerceReceivableKinds.Payment && x.Reference == reference,
                    cancellationToken);
                var entry = await receivables.RecordAsync(tenantKey, organizationId, CommerceReceivableKinds.Payment, -Math.Abs(line.Amount),
                    reference, Truncate(line.Description, 500), Source, line.Date ?? DateTimeOffset.UtcNow, match.OrderId, cancellationToken);
                entryId = entry?.Id;
                status = existed ? "already_recorded" : entry is null ? BankMatchStatuses.Unmatched : "recorded";
            }
            results.Add(new BankStatementLineResult(index + 1, status, match.Rule, match.OrganizationId,
                match.OrganizationId is { } id && names.TryGetValue(id, out var name) ? name : null, match.OrderId, line.Amount, reference, entryId));
        }

        return new BankStatementImportReport(
            dryRun,
            results.Count(r => r.Status is BankMatchStatuses.Matched or "recorded" or "already_recorded"),
            results.Count(r => r.Status == "recorded"),
            results.Count(r => r.Status == "already_recorded"),
            results.Count(r => r.Status == BankMatchStatuses.Unmatched),
            results.Count(r => r.Status == BankMatchStatuses.Ambiguous),
            results.Count(r => r.Status == BankMatchStatuses.Skipped),
            results);
    }

    /// <summary>The bank's own reference; without one, a hash of date, amount and description (same line, same key).</summary>
    internal static string ReferenceFor(BankStatementLine line)
    {
        var bank = (line.BankReference ?? "").Trim();
        if (bank.Length > 0) return Truncate("bank:" + bank, 200);
        var material = $"{line.Date?.UtcDateTime:yyyy-MM-dd}|{line.Amount:0.####}|{(line.Description ?? "").Trim()}";
        return "bank-hash:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)), 0, 16);
    }

    private static string Truncate(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length > max ? text[..max] : text;
    }
}
