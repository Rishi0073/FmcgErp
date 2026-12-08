namespace FmcgErp.Domain;

public class SalesInvoice
{
    public long Id { get; set; }
    public int CompanyId { get; set; }

    public string InvoiceNumber { get; set; } = "";
    public DateTime InvoiceDateUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Indian financial year label, e.g. "2026-27". Invoice numbers restart each year.</summary>
    public string FinancialYear { get; set; } = "";

    public int? CustomerId { get; set; }
    /// <summary>Kept on the invoice so a walk-in name survives without creating a party row.</summary>
    public string CustomerName { get; set; } = "Cash Customer";
    public string? CustomerMobile { get; set; }
    public string? CustomerGstin { get; set; }
    public string? CustomerStateCode { get; set; }

    public PriceTier PriceTier { get; set; } = PriceTier.Retail;
    public int WarehouseId { get; set; }

    /// <summary>False when the buyer is in another state, which makes the invoice IGST.</summary>
    public bool IsIntraState { get; set; } = true;

    public decimal GrossAmount { get; set; }
    public decimal LineDiscountTotal { get; set; }
    /// <summary>Extra discount applied to the whole bill after line discounts.</summary>
    public decimal BillDiscountAmount { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal CgstAmount { get; set; }
    public decimal SgstAmount { get; set; }
    public decimal IgstAmount { get; set; }
    public decimal CessAmount { get; set; }
    /// <summary>Difference introduced by rounding the grand total to the nearest rupee.</summary>
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }

    public decimal PaidAmount { get; set; }
    /// <summary>GrandTotal minus PaidAmount. Non-zero means the bill went on credit.</summary>
    public decimal BalanceAmount { get; set; }

    public InvoiceStatus Status { get; set; } = InvoiceStatus.Completed;
    public string? Notes { get; set; }

    /// <summary>
    /// Which language this bill was rung up in — "en", "hi" or "ta". Stored on the document rather
    /// than read from settings at print time, so a reprint months later comes out in the language
    /// the customer was actually handed, even after the shop has changed its default.
    ///
    /// Null on bills written before the counter offered the choice; those fall back to the setting.
    /// </summary>
    public string? PrintLanguageCode { get; set; }

    public int? UserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<SalesInvoiceLine> Lines { get; set; } = new();
    public List<SalesPayment> Payments { get; set; } = new();
}

public class SalesInvoiceLine
{
    public long Id { get; set; }
    public long SalesInvoiceId { get; set; }
    public int LineNumber { get; set; }

    /// <summary>
    /// Null for a Quick Sale line — an item rung up with just a price and a quantity, with no
    /// product record behind it. The counter must never be blocked because something has not
    /// been added to the catalogue yet.
    /// </summary>
    public int? ProductId { get; set; }
    public int? BatchId { get; set; }

    /// <summary>
    /// Snapshot of the product name at billing time so history survives renames. May be empty
    /// on a Quick Sale line, where naming the item is optional.
    /// </summary>
    public string ProductName { get; set; } = "";

    /// <summary>
    /// The same name in Hindi and Tamil, snapshotted alongside the English one for the same reason
    /// the tax rate and cost price are: a bill is a document, and reprinting it years later must
    /// reproduce what the customer was handed — not whatever the product happens to be called now.
    ///
    /// Null when the product had no translation, or when the cashier renamed the line by hand.
    /// Either way the print falls back to <see cref="ProductName"/>.
    /// </summary>
    public string? ProductNameHindi { get; set; }
    public string? ProductNameTamil { get; set; }

    /// <summary>True when this line was rung up as a Quick Sale rather than from the catalogue.</summary>
    public bool IsQuickSale { get; set; }

    /// <summary>How this line reached the bill. Internal only — never printed for the customer.</summary>
    public BillLineOrigin Origin { get; set; } = BillLineOrigin.Catalog;


    /// <summary>What to show on screen and on the receipt when the item was never named.</summary>
    public string DisplayName =>
        string.IsNullOrWhiteSpace(ProductName) ? "Item" : ProductName;

    /// <summary>
    /// The name to print for the language this bill was rung up in, falling back to the English
    /// snapshot when the product carries no translation. Mirrors
    /// <c>Product.GetLocalizedName</c>, but reads the bill's own snapshot rather than the
    /// catalogue — so a reprint is not rewritten by a later rename, and a Quick Sale line with no
    /// product behind it still prints whatever the cashier typed.
    /// </summary>
    public string LocalizedName(string? languageCode)
    {
        var translated = languageCode switch
        {
            "ta" => ProductNameTamil,
            "hi" => ProductNameHindi,
            _ => null,
        };

        return string.IsNullOrWhiteSpace(translated) ? DisplayName : translated;
    }
    public string? HsnCode { get; set; }
    public string UomCode { get; set; } = "PCS";

    public decimal Quantity { get; set; }
    /// <summary>Unit price as entered — inclusive or exclusive of tax per the product setting.</summary>
    public decimal UnitPrice { get; set; }
    public decimal Mrp { get; set; }
    public bool IsPriceInclusiveOfTax { get; set; }

    public DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public decimal DiscountAmount { get; set; }

    public decimal GstRate { get; set; }
    public decimal CessRate { get; set; }

    public decimal TaxableAmount { get; set; }
    public decimal CgstAmount { get; set; }
    public decimal SgstAmount { get; set; }
    public decimal IgstAmount { get; set; }
    public decimal CessAmount { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>Purchase price at billing time, retained so profit reports do not shift later.</summary>
    public decimal CostPrice { get; set; }

    public SalesInvoice? Invoice { get; set; }
    public Product? Product { get; set; }
}

/// <summary>One row per tender. A split payment writes several rows against the same invoice.</summary>
public class SalesPayment
{
    public long Id { get; set; }
    public long SalesInvoiceId { get; set; }
    public PaymentMode Mode { get; set; }
    public decimal Amount { get; set; }
    public string? ReferenceNumber { get; set; }
    public DateTime PaidAtUtc { get; set; } = DateTime.UtcNow;

    public SalesInvoice? Invoice { get; set; }
}

/// <summary>
/// A bill parked mid-sale so the counter can serve someone else.
///
/// Deliberately not a SalesInvoice: it has no invoice number, is not a completed sale, and must
/// never appear in takings. It is written to the database rather than kept in memory so a power
/// cut or a crash does not lose a half-rung order the customer is standing there waiting for.
/// </summary>
public class HeldBill
{
    public long Id { get; set; }
    public int CompanyId { get; set; }

    /// <summary>Stable id for this parked cart, so two held bills can never be confused.</summary>
    public Guid SessionId { get; set; } = Guid.NewGuid();

    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public PriceTier PriceTier { get; set; } = PriceTier.Retail;

    public DateTime HeldAtUtc { get; set; } = DateTime.UtcNow;
    public int? UserId { get; set; }

    public Party? Customer { get; set; }
    public List<HeldBillLine> Lines { get; set; } = new();
}

public class HeldBillLine
{
    public long Id { get; set; }
    public long HeldBillId { get; set; }

    public int? ProductId { get; set; }
    public bool IsQuickSale { get; set; }
    public BillLineOrigin Origin { get; set; } = BillLineOrigin.Catalog;

    public string ProductName { get; set; } = "";

    /// <summary>Parked alongside the English name so a resumed bill can still print in any language.</summary>
    public string? ProductNameHindi { get; set; }
    public string? ProductNameTamil { get; set; }

    public string UomCode { get; set; } = "PCS";
    public string? HsnCode { get; set; }
    public decimal GstRate { get; set; }
    public decimal CessRate { get; set; }
    public bool IsPriceInclusiveOfTax { get; set; } = true;
    public decimal CostPrice { get; set; }
    public decimal Mrp { get; set; }
    public bool IsWeighed { get; set; }

    public decimal Quantity { get; set; }

    /// <summary>The rate as parked, including any the cashier had already negotiated down.</summary>
    public decimal UnitPrice { get; set; }

    public HeldBill? Bill { get; set; }
}

/// <summary>
/// Goods a customer brought back. Always tied to the bill they were sold on, so the shop can
/// always answer "returned against what".
///
/// A return never edits the original bill. That bill stays exactly as it was sold — this is a
/// separate document that offsets it.
/// </summary>
public class SalesReturn
{
    public long Id { get; set; }
    public int CompanyId { get; set; }

    /// <summary>e.g. "SR/2026-27/00001", from the existing SalesReturn number series.</summary>
    public string ReturnNumber { get; set; } = "";

    public long SalesInvoiceId { get; set; }
    /// <summary>Copied so the return document reads on its own, even years later.</summary>
    public string InvoiceNumber { get; set; } = "";

    public int? CustomerId { get; set; }
    public string CustomerName { get; set; } = "Cash Customer";

    public decimal ReturnAmount { get; set; }

    /// <summary>
    /// How the money went back. Against a bill still on credit it reduces what is owed; against
    /// a bill already settled it is a refund out of the drawer or the bank.
    /// </summary>
    public ReturnSettlement Settlement { get; set; }

    public string? Reason { get; set; }

    public int? UserId { get; set; }
    public DateTime ReturnedAtUtc { get; set; } = DateTime.UtcNow;

    public SalesInvoice? Invoice { get; set; }
    public Party? Customer { get; set; }
    public List<SalesReturnLine> Lines { get; set; } = new();
}

public enum ReturnSettlement
{
    /// <summary>Taken off what the customer still owes on the bill.</summary>
    AgainstOutstanding = 0,

    /// <summary>Cash handed back across the counter.</summary>
    RefundCash = 1,

    /// <summary>Sent back by UPI or bank transfer.</summary>
    RefundOnline = 2,
}

public class SalesReturnLine
{
    public long Id { get; set; }
    public long SalesReturnId { get; set; }

    /// <summary>The invoice line being returned against, which is what caps the quantity.</summary>
    public long SalesInvoiceLineId { get; set; }

    public int? ProductId { get; set; }
    public string ProductName { get; set; } = "";

    /// <summary>Copied from the invoice line, so the credit note prints in the bill's language.</summary>
    public string? ProductNameHindi { get; set; }
    public string? ProductNameTamil { get; set; }

    public string UomCode { get; set; } = "PCS";

    public decimal Quantity { get; set; }

    /// <summary>The rate the item was actually sold at, not today's price.</summary>
    public decimal UnitPrice { get; set; }

    public decimal LineTotal { get; set; }

    /// <summary>The returned item's name in the credit note's language, English if untranslated.</summary>
    public string LocalizedName(string? languageCode)
    {
        var translated = languageCode switch
        {
            "ta" => ProductNameTamil,
            "hi" => ProductNameHindi,
            _ => null,
        };

        if (!string.IsNullOrWhiteSpace(translated)) return translated;

        return string.IsNullOrWhiteSpace(ProductName) ? "Item" : ProductName;
    }

    public SalesReturn? Return { get; set; }
}
