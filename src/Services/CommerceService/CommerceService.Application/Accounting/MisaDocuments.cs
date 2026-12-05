using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using His.Hope.CommerceService.Application.Pricing;

namespace His.Hope.CommerceService.Application.Accounting;

/// <summary>
/// One sold line with the price the buyer paid (VAT included, as in the catalog), and the MISA item it books to.
/// </summary>
public sealed record MisaSoldLine(
    string ItemCode,
    string ItemName,
    string UnitName,
    string StockCode,
    int ItemType,
    string SaleAccount,
    decimal Quantity,
    decimal GrossAmount);

/// <summary>A line split for an accounting document: amount before VAT, VAT, and the unit price before VAT.</summary>
public sealed record MisaDocumentLine(
    string ItemCode,
    string ItemName,
    string UnitName,
    string StockCode,
    int ItemType,
    string SaleAccount,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal VatAmount);

/// <summary>Who bought: a company (tax code) or a person (no tax code).</summary>
public sealed record MisaBuyer(string CustomerCode, string Name, string TaxCode, string Address, string Email, string Phone);

/// <summary>
/// A shipped order as MISA sees it: one sales voucher in AMIS and one VAT invoice in meInvoice. Lines keep the amount the
/// buyer paid: the VAT of a line is its gross minus its amount before VAT, so the totals equal the order total.
/// </summary>
public sealed record MisaSale(
    Guid RefId,
    string RefNo,
    DateOnly Date,
    MisaBuyer Buyer,
    string Memo,
    int DueDays,
    decimal VatRatePercent,
    IReadOnlyList<MisaDocumentLine> Lines)
{
    public decimal TotalAmount => Lines.Sum(x => x.Amount);
    public decimal TotalVat => Lines.Sum(x => x.VatAmount);
    public decimal Total => TotalAmount + TotalVat;
}

/// <summary>Money received from a customer: by bank transfer (Thu tiền gửi) or in cash (Thu tiền mặt, COD).</summary>
public sealed record MisaReceipt(Guid RefId, string RefNo, DateOnly Date, MisaBuyer Buyer, decimal Amount, bool Cash, string Memo);

/// <summary>Account numbers for documents Commerce pushes. Defaults follow Nacoms' AMIS (Tài khoản ngầm định).</summary>
public sealed record MisaAccounts(
    string Receivable = "131",
    string DefaultSale = "5112",
    string Vat = "33311",
    string Bank = "11211",
    string Cash = "1111",
    string Cost = "632");

public static class MisaDocuments
{
    /// <summary>
    /// Splits VAT-included lines: amount before VAT = gross / (1 + rate), rounded to the currency; VAT = gross − amount.
    /// The unit price before VAT keeps 4 decimals, as AMIS and meInvoice do.
    /// </summary>
    public static IReadOnlyList<MisaDocumentLine> Split(IEnumerable<MisaSoldLine> lines, decimal vatRatePercent, string currency = "VND")
    {
        var rate = vatRatePercent / 100m;
        return lines.Select(line =>
        {
            var amount = CommercePricing.Round(line.GrossAmount / (1 + rate), currency);
            var unit = line.Quantity == 0 ? 0 : Math.Round(amount / line.Quantity, 4, MidpointRounding.AwayFromZero);
            return new MisaDocumentLine(line.ItemCode, line.ItemName, line.UnitName, line.StockCode, line.ItemType, line.SaleAccount,
                line.Quantity, unit, amount, line.GrossAmount - amount);
        }).ToArray();
    }

    /// <summary>AMIS encodes VAT as 0/5/8/10; anything else is "khác" (-3) with the rate beside it.</summary>
    public static int AmisVatRate(decimal percent) => percent is 0m or 5m or 8m or 10m ? (int)percent : -3;

    public static string MeInvoiceVatRateName(decimal percent) =>
        percent is 0m or 5m or 8m or 10m
            ? $"{percent.ToString("0", CultureInfo.InvariantCulture)}%"
            : $"KHAC:{percent.ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>AMIS customer (save_dictionary, dictionary_type 1): an organisation keyed by its code (Nacoms uses the tax code).</summary>
    public static object AmisCustomer(Guid refId, MisaBuyer buyer, Guid branchId, bool person) => new Dictionary<string, object?>
    {
        ["dictionary_type"] = 1,
        ["State"] = 1,
        ["branch_id"] = branchId,
        ["account_object_id"] = refId,
        ["account_object_code"] = buyer.CustomerCode,
        ["account_object_name"] = buyer.Name,
        ["account_object_type"] = person ? 1 : 0,
        ["gender"] = 0,
        ["company_tax_code"] = buyer.TaxCode,
        ["address"] = buyer.Address,
        ["inactive"] = false,
        ["is_vendor"] = false,
        ["is_customer"] = true,
        ["is_employee"] = false,
        ["einvoice_contact_email"] = buyer.Email,
        ["einvoice_contact_mobile"] = buyer.Phone,
    };

    /// <summary>
    /// AMIS sales voucher (voucher_type 13, reftype 3530 "bán hàng chưa thu tiền"): Nợ 131 / Có the item's revenue account,
    /// VAT to 33311. Money received is pushed separately as a receipt, as Commerce's receivables ledger records it.
    /// With <paramref name="withOutward"/> AMIS also proposes the outward stock voucher (xuất kho, Nợ 632 / Có kho).
    /// </summary>
    public static object AmisSalesVoucher(MisaSale sale, Guid branchId, MisaAccounts accounts, bool withOutward)
    {
        var date = Date(sale.Date);
        var voucher = new Dictionary<string, object?>
        {
            ["voucher_type"] = 13,
            ["reftype"] = 3530,
            ["org_refid"] = sale.RefId,
            ["org_refno"] = sale.RefNo,
            ["branch_id"] = branchId,
            ["is_sale_with_outward"] = withOutward,
            ["posted_date"] = date,
            ["refdate"] = date,
            ["currency_id"] = "VND",
            ["exchange_rate"] = 1,
            ["discount_type"] = 0,
            ["include_invoice"] = 0,
            ["account_object_code"] = sale.Buyer.CustomerCode,
            ["account_object_name"] = sale.Buyer.Name,
            ["account_object_tax_code"] = sale.Buyer.TaxCode,
            ["account_object_address"] = sale.Buyer.Address,
            ["journal_memo"] = sale.Memo,
            ["due_day"] = sale.DueDays,
            ["total_sale_amount_oc"] = sale.TotalAmount,
            ["total_sale_amount"] = sale.TotalAmount,
            ["total_amount_oc"] = sale.TotalAmount,
            ["total_amount"] = sale.TotalAmount,
            ["total_discount_amount_oc"] = 0m,
            ["total_discount_amount"] = 0m,
            ["total_vat_amount_oc"] = sale.TotalVat,
            ["total_vat_amount"] = sale.TotalVat,
            ["detail"] = sale.Lines.Select((line, index) => new Dictionary<string, object?>
            {
                ["sort_order"] = index + 1,
                ["inventory_item_code"] = line.ItemCode,
                ["inventory_item_name"] = line.ItemName,
                ["description"] = line.ItemName,
                ["inventory_item_type"] = line.ItemType,
                ["stock_code"] = line.StockCode,
                ["unit_name"] = line.UnitName,
                ["main_unit_name"] = line.UnitName,
                ["main_quantity"] = line.Quantity,
                ["main_convert_rate"] = 1,
                ["main_unit_price"] = line.UnitPrice,
                ["quantity"] = line.Quantity,
                ["unit_price"] = line.UnitPrice,
                ["amount_oc"] = line.Amount,
                ["amount"] = line.Amount,
                ["discount_rate"] = 0,
                ["discount_amount_oc"] = 0m,
                ["discount_amount"] = 0m,
                ["vat_rate"] = AmisVatRate(sale.VatRatePercent),
                ["other_vat_rate"] = AmisVatRate(sale.VatRatePercent) == -3 ? sale.VatRatePercent : null,
                ["vat_amount_oc"] = line.VatAmount,
                ["vat_amount"] = line.VatAmount,
                ["exchange_rate_operator"] = "*",
                ["debit_account"] = accounts.Receivable,
                ["credit_account"] = string.IsNullOrWhiteSpace(line.SaleAccount) ? accounts.DefaultSale : line.SaleAccount,
                ["sale_account"] = string.IsNullOrWhiteSpace(line.SaleAccount) ? accounts.DefaultSale : line.SaleAccount,
                ["vat_account"] = accounts.Vat,
                ["account_object_code"] = sale.Buyer.CustomerCode,
                ["is_description"] = false,
                ["is_promotion"] = false,
            }).ToArray(),
        };
        if (withOutward)
            voucher["in_outward"] = new Dictionary<string, object?>
            {
                ["refid"] = sale.RefId,
                ["reftype"] = 2020,
                ["account_object_code"] = sale.Buyer.CustomerCode,
                ["posted_date"] = date,
                ["refdate"] = date,
                ["refno_finance"] = sale.RefNo,
            };
        return voucher;
    }

    /// <summary>
    /// AMIS receipt of a customer payment: bank (voucher_type 1, reftype 1500, reason 29, Nợ 11211 / Có 131) or cash
    /// (voucher_type 5, reftype 1010, reason 14, Nợ 1111 / Có 131).
    /// </summary>
    public static object AmisReceipt(MisaReceipt receipt, Guid branchId, MisaAccounts accounts, string bankAccountNumber)
    {
        var date = Date(receipt.Date);
        var voucher = new Dictionary<string, object?>
        {
            ["voucher_type"] = receipt.Cash ? 5 : 1,
            ["reftype"] = receipt.Cash ? 1010 : 1500,
            ["reason_type_id"] = receipt.Cash ? 14 : 29,
            ["org_refid"] = receipt.RefId,
            ["org_refno"] = receipt.RefNo,
            ["branch_id"] = branchId,
            ["posted_date"] = date,
            ["refdate"] = date,
            ["currency_id"] = "VND",
            ["exchange_rate"] = 1,
            ["account_object_code"] = receipt.Buyer.CustomerCode,
            ["account_object_name"] = receipt.Buyer.Name,
            ["account_object_address"] = receipt.Buyer.Address,
            ["journal_memo"] = receipt.Memo,
            ["total_amount_oc"] = receipt.Amount,
            ["total_amount"] = receipt.Amount,
            ["detail"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["sort_order"] = 1,
                    ["description"] = receipt.Memo,
                    ["amount_oc"] = receipt.Amount,
                    ["amount"] = receipt.Amount,
                    ["debit_account"] = receipt.Cash ? accounts.Cash : accounts.Bank,
                    ["credit_account"] = accounts.Receivable,
                    ["account_object_code"] = receipt.Buyer.CustomerCode,
                },
            },
        };
        if (!receipt.Cash && !string.IsNullOrWhiteSpace(bankAccountNumber))
            voucher["bank_account_number"] = bankAccountNumber;
        if (receipt.Cash)
            voucher["account_object_contact_name"] = receipt.Buyer.Name;
        return voucher;
    }

    /// <summary>meInvoice InvoiceData for <c>POST /invoice/publishing</c> (VAT invoice, one per shipped order).</summary>
    public static object MeInvoice(MisaSale sale, string invSeries, string invTemplateNo, bool sendEmail)
    {
        var rateName = MeInvoiceVatRateName(sale.VatRatePercent);
        var company = !string.IsNullOrWhiteSpace(sale.Buyer.TaxCode);
        return new Dictionary<string, object?>
        {
            ["RefID"] = sale.RefId.ToString("D"),
            ["InvSeries"] = invSeries,
            ["InvTemplateNo"] = invTemplateNo,
            ["InvDate"] = Date(sale.Date),
            ["CurrencyCode"] = "VND",
            ["ExchangeRate"] = 1,
            ["IsInvoiceSummary"] = false,
            ["PaymentMethodName"] = "TM/CK",
            ["IsSendEmail"] = sendEmail && !string.IsNullOrWhiteSpace(sale.Buyer.Email),
            ["ReceiverName"] = sale.Buyer.Name,
            ["ReceiverEmail"] = sale.Buyer.Email,
            ["BuyerCode"] = sale.Buyer.CustomerCode,
            ["BuyerLegalName"] = company ? sale.Buyer.Name : "",
            ["BuyerFullName"] = company ? "" : sale.Buyer.Name,
            ["BuyerTaxCode"] = sale.Buyer.TaxCode,
            ["BuyerAddress"] = sale.Buyer.Address,
            ["BuyerEmail"] = sale.Buyer.Email,
            ["BuyerPhoneNumber"] = sale.Buyer.Phone,
            ["BuyerOrderCode"] = sale.RefNo,
            ["TotalSaleAmountOC"] = sale.TotalAmount,
            ["TotalSaleAmount"] = sale.TotalAmount,
            ["TotalDiscountAmountOC"] = 0m,
            ["TotalDiscountAmount"] = 0m,
            ["TotalAmountWithoutVATOC"] = sale.TotalAmount,
            ["TotalAmountWithoutVAT"] = sale.TotalAmount,
            ["TotalVATAmountOC"] = sale.TotalVat,
            ["TotalVATAmount"] = sale.TotalVat,
            ["TotalAmountOC"] = sale.Total,
            ["TotalAmount"] = sale.Total,
            ["OptionUserDefined"] = new Dictionary<string, object?>
            {
                ["MainCurrency"] = "VND",
                ["QuantityDecimalDigits"] = "2",
                ["UnitPriceOCDecimalDigits"] = "4",
                ["UnitPriceDecimalDigits"] = "4",
                ["AmountOCDecimalDigits"] = "0",
                ["AmountDecimalDigits"] = "0",
                ["CoefficientDecimalDigits"] = "0",
                ["ExchangRateDecimalDigits"] = "0",
            },
            ["OriginalInvoiceDetail"] = sale.Lines.Select((line, index) => new Dictionary<string, object?>
            {
                ["ItemType"] = 1,
                ["SortOrder"] = index + 1,
                ["LineNumber"] = index + 1,
                ["ItemCode"] = line.ItemCode,
                ["ItemName"] = line.ItemName,
                ["UnitName"] = line.UnitName,
                ["Quantity"] = line.Quantity,
                ["UnitPrice"] = line.UnitPrice,
                ["AmountOC"] = line.Amount,
                ["Amount"] = line.Amount,
                ["DiscountRate"] = 0,
                ["DiscountAmountOC"] = 0m,
                ["DiscountAmount"] = 0m,
                ["AmountWithoutVATOC"] = line.Amount,
                ["AmountWithoutVAT"] = line.Amount,
                ["VATRateName"] = rateName,
                ["VATAmountOC"] = line.VatAmount,
                ["VATAmount"] = line.VatAmount,
            }).ToArray(),
            ["TaxRateInfo"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["VATRateName"] = rateName,
                    ["AmountWithoutVATOC"] = sale.TotalAmount,
                    ["VATAmountOC"] = sale.TotalVat,
                },
            },
        };
    }

    /// <summary>AMIS callback signature: lower-case hex HMAC-SHA256 of the raw <c>data</c> string, keyed with the ClientID.</summary>
    public static bool AmisSignatureValid(string data, string signature, string clientId)
    {
        if (string.IsNullOrEmpty(data) || string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(clientId)) return false;
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(clientId));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant()));
    }
}
