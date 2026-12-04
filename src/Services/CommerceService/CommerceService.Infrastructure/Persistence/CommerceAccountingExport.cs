using System.Globalization;
using System.Text;
using His.Hope.CommerceService.Application.Pricing;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>
/// Step 7 (file route) of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md: CSV files the accountant
/// imports into MISA AMIS Kế toán ("Nhập khẩu từ Excel"): customers, sales vouchers (one row per order line,
/// written when a company order ships) and cash receipts. UTF-8 with BOM so Excel and AMIS read Vietnamese.
/// Column names follow AMIS's own wording; the accountant maps them to the AMIS template on import.
/// </summary>
public sealed class CommerceAccountingExport(IDbContextFactory<CommerceDbContext> dbFactory)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "customers", "sales", "receipts" };

    public async Task<string> ExportAsync(string tenantKey, string kind, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var csv = new StringBuilder("﻿");
        switch (kind)
        {
            case "customers":
                await CustomersAsync(db, tenantKey, csv, cancellationToken);
                break;
            case "sales":
                await SalesAsync(db, tenantKey, from, to, csv, cancellationToken);
                break;
            case "receipts":
                await ReceiptsAsync(db, tenantKey, from, to, csv, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "customers, sales or receipts");
        }
        return csv.ToString();
    }

    private static async Task CustomersAsync(CommerceDbContext db, string tenantKey, StringBuilder csv, CancellationToken ct)
    {
        Row(csv, "Mã khách hàng", "Tên khách hàng", "Mã số thuế/CCCD chủ hộ", "Địa chỉ", "Điều khoản thanh toán", "Số ngày được nợ", "Số nợ tối đa", "Trạng thái");
        var organizations = await db.BuyerOrganizations.AsNoTracking().Where(x => x.TenantKey == tenantKey).OrderBy(x => x.Code).ToListAsync(ct);
        var billing = await db.BuyerAddresses.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Kind == "billing" && x.Active)
            .OrderByDescending(x => x.IsDefault)
            .ToListAsync(ct);
        foreach (var org in organizations)
        {
            var address = billing.FirstOrDefault(a => a.OrganizationId == org.Id);
            Row(csv,
                CustomerCode(org),
                org.LegalName,
                org.TaxCode,
                address is null ? "" : Join(address.Line, address.Ward, address.Province),
                org.PaymentTerms,
                Application.Organizations.BuyerPaymentTerms.DueDays(org.PaymentTerms).ToString(CultureInfo.InvariantCulture),
                Money(org.CreditLimit),
                org.Status);
        }
    }

    private static async Task SalesAsync(CommerceDbContext db, string tenantKey, DateTimeOffset from, DateTimeOffset to, StringBuilder csv, CancellationToken ct)
    {
        Row(csv, "Ngày hạch toán", "Số chứng từ", "Mã khách hàng", "Tên khách hàng", "Mã số thuế", "Diễn giải", "Mã hàng", "Tên hàng",
            "ĐVT", "Số lượng", "Đơn giá (đã gồm thuế)", "Thành tiền (đã gồm thuế)", "Thuế suất GTGT (%)", "Tiền thuế GTGT", "Hạn thanh toán", "Mã đơn Commerce");
        var invoices = await db.ReceivableEntries.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.Kind == CommerceReceivableKinds.Invoice && x.OrderId != null && x.OccurredAt >= from && x.OccurredAt < to)
            .OrderBy(x => x.OccurredAt)
            .ToListAsync(ct);
        var orderIds = invoices.Select(x => x.OrderId!.Value).ToArray();
        var orders = await db.Orders.AsNoTracking().Include(x => x.Lines).Where(x => x.TenantKey == tenantKey && orderIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var organizations = await db.BuyerOrganizations.AsNoTracking().Where(x => x.TenantKey == tenantKey).ToDictionaryAsync(x => x.Id, ct);
        foreach (var invoice in invoices)
        {
            if (!orders.TryGetValue(invoice.OrderId!.Value, out var order) || !organizations.TryGetValue(invoice.OrganizationId, out var org)) continue;
            var number = "BH-" + order.Id.ToString("N")[..8].ToUpperInvariant();
            var lines = order.Lines.OrderBy(l => l.Sku).ToList();
            // VAT per line from the order's rate; the last line takes the rounding remainder so the lines add up to the order's VAT.
            var remainingVat = order.VatAmount;
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var gross = line.UnitPrice * line.Quantity;
                var vat = i == lines.Count - 1
                    ? remainingVat
                    : order.VatRate == 0 ? 0 : CommercePricing.Round(gross * order.VatRate / (1 + order.VatRate), order.Currency);
                remainingVat -= vat;
                Row(csv,
                    invoice.OccurredAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    number,
                    CustomerCode(org),
                    org.LegalName,
                    org.TaxCode,
                    string.IsNullOrWhiteSpace(order.PoNumber) ? $"Bán hàng đơn {number}" : $"Bán hàng theo PO {order.PoNumber}",
                    line.Sku,
                    line.Name,
                    line.Uom,
                    line.Quantity.ToString(CultureInfo.InvariantCulture),
                    Money(line.UnitPrice),
                    Money(gross),
                    (order.VatRate * 100).ToString("0.##", CultureInfo.InvariantCulture),
                    Money(vat),
                    invoice.DueAt?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "",
                    order.Id.ToString("D"));
            }
        }
    }

    private static async Task ReceiptsAsync(CommerceDbContext db, string tenantKey, DateTimeOffset from, DateTimeOffset to, StringBuilder csv, CancellationToken ct)
    {
        Row(csv, "Ngày hạch toán", "Số chứng từ", "Mã khách hàng", "Tên khách hàng", "Số tiền", "Diễn giải", "Loại", "Nguồn", "Mã đơn Commerce");
        var entries = await db.ReceivableEntries.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && (x.Kind == CommerceReceivableKinds.Payment || x.Kind == CommerceReceivableKinds.CreditNote) &&
                        x.OccurredAt >= from && x.OccurredAt < to)
            .OrderBy(x => x.OccurredAt)
            .ToListAsync(ct);
        var organizations = await db.BuyerOrganizations.AsNoTracking().Where(x => x.TenantKey == tenantKey).ToDictionaryAsync(x => x.Id, ct);
        foreach (var entry in entries)
        {
            if (!organizations.TryGetValue(entry.OrganizationId, out var org)) continue;
            Row(csv,
                entry.OccurredAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(entry.Reference) ? "PT-" + entry.Id.ToString("N")[..8].ToUpperInvariant() : entry.Reference,
                CustomerCode(org),
                org.LegalName,
                Money(Math.Abs(entry.Amount)),
                string.IsNullOrWhiteSpace(entry.Note) ? (entry.Kind == CommerceReceivableKinds.Payment ? "Thu tiền khách hàng" : "Giảm trừ công nợ") : entry.Note,
                entry.Kind,
                entry.Source,
                entry.OrderId?.ToString("D") ?? "");
        }
    }

    /// <summary>The MISA customer code when known (usually the tax code), otherwise Commerce's code.</summary>
    private static string CustomerCode(CommerceBuyerOrganizationEntity org) =>
        string.IsNullOrWhiteSpace(org.ErpCustomerCode) ? org.Code : org.ErpCustomerCode;

    private static string Money(decimal? value) =>
        value is { } amount ? amount.ToString("0.####", CultureInfo.InvariantCulture) : "";

    private static string Join(params string[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static void Row(StringBuilder csv, params string[] values)
    {
        csv.AppendJoin(',', values.Select(Escape));
        csv.Append("\r\n");
    }

    /// <summary>RFC 4180 quoting; a leading =,+,-,@ is prefixed with ' so spreadsheets do not run it as a formula.</summary>
    private static string Escape(string? value)
    {
        var text = value ?? "";
        if (text.Length > 0 && "=+-@".Contains(text[0]) && !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            text = "'" + text;
        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
