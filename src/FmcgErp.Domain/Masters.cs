namespace FmcgErp.Domain;

/// <summary>Books are kept per company; every transactional row carries a CompanyId.</summary>
public class Company
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? LegalName { get; set; }
    public string? Address1 { get; set; }
    public string? Address2 { get; set; }
    public string? City { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Gstin { get; set; }
    public string? FssaiNumber { get; set; }

    /// <summary>Two-digit GST state code of the place of business. Drives CGST+SGST vs IGST.</summary>
    public string StateCode { get; set; } = "27";
    public string StateName { get; set; } = "Maharashtra";

    public string? LogoPath { get; set; }
    public string? InvoiceFooterNote { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// When false the whole business runs tax-free: bills are plain MRP totals, no CGST/SGST is
    /// charged or shown, and the A4 document prints as a bill of supply rather than a tax
    /// invoice. Turn it on if the business registers for GST — the per-product rates are still
    /// stored, so nothing has to be re-entered.
    /// </summary>
    public bool IsGstEnabled { get; set; }
}

public class Brand
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class Category
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    public int? ParentId { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Position on the counter's category strip, so the busiest sit nearest the top.</summary>
    public int SortOrder { get; set; }
}

/// <summary>
/// Unit of measure. <see cref="ConversionToBase"/> expresses this unit in the product's base unit,
/// e.g. Gram has ConversionToBase 0.001 against a Kg base so 250 g bills as 0.25 kg.
/// </summary>
public class Uom
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public UomType Type { get; set; } = UomType.Unit;
    public decimal ConversionToBase { get; set; } = 1m;
    /// <summary>Decimal places allowed when entering a quantity in this unit.</summary>
    public int QuantityPrecision { get; set; }
}

public class Warehouse
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Customers, suppliers and feriwalas share one table; <see cref="Type"/> discriminates.</summary>
public class Party
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public PartyType Type { get; set; } = PartyType.Customer;

    public string Name { get; set; } = "";
    public string? Mobile { get; set; }
    public string? AlternateMobile { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Pincode { get; set; }

    public string? Gstin { get; set; }
    /// <summary>Buyer's GST state code. When it differs from the company's, the invoice is IGST.</summary>
    public string? StateCode { get; set; }

    /// <summary>Default price column applied when this party is selected on a bill.</summary>
    public PriceTier PriceTier { get; set; } = PriceTier.Retail;

    public decimal CreditLimit { get; set; }
    /// <summary>Positive means the party owes us money.</summary>
    public decimal OutstandingBalance { get; set; }
    public decimal OpeningBalance { get; set; }

    /// <summary>Delivery route, used to group feriwala settlements.</summary>
    public string? RouteName { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Money collected against what a party owes, separate from any single bill.
///
/// A customer settles several bills with one payment far more often than they settle exactly
/// one, so a receipt is recorded against the party and the outstanding balance is reduced —
/// rather than pretending the money belongs to a particular invoice.
/// </summary>
public class PartyPayment
{
    public long Id { get; set; }
    public int CompanyId { get; set; }
    public int PartyId { get; set; }

    /// <summary>Unique receipt number, e.g. "RCP/2026-27/00501". Blank on rows predating receipts.</summary>
    public string ReceiptNumber { get; set; } = "";

    /// <summary>Total received: always <see cref="CashAmount"/> + <see cref="OnlineAmount"/>.</summary>
    public decimal Amount { get; set; }

    /// <summary>
    /// Cash and bank money are never added together anywhere in this system, so a receipt stores
    /// the two figures rather than one total and a mode — one collection can be part cash, part
    /// UPI, and the drawer only ever holds the cash half.
    /// </summary>
    public decimal CashAmount { get; set; }
    public decimal OnlineAmount { get; set; }

    /// <summary>Kept for rows written before the split columns existed.</summary>
    public PaymentMode Mode { get; set; } = PaymentMode.Cash;

    public string? ReferenceNumber { get; set; }
    public string? Notes { get; set; }

    /// <summary>Party balance immediately after this receipt, so the ledger reads straight down.</summary>
    public decimal BalanceAfter { get; set; }

    /// <summary>
    /// A receipt is never deleted. Reversing it writes the money back onto the customer's
    /// balance and leaves both the original and the reversal on the record.
    /// </summary>
    public bool IsReversed { get; set; }
    public DateTime? ReversedAtUtc { get; set; }
    public string? ReversalReason { get; set; }
    public int? ReversedByUserId { get; set; }

    public int? UserId { get; set; }
    public DateTime PaidAtUtc { get; set; } = DateTime.UtcNow;

    public Party? Party { get; set; }
    public List<PaymentAllocation> Allocations { get; set; } = new();
}

/// <summary>
/// Ties part of a receipt to the bill it settles, so "which bills has this customer paid off"
/// is answerable. A receipt may be left unallocated — money on account against the balance as a
/// whole — which is how a busy counter usually takes it.
/// </summary>
public class PaymentAllocation
{
    public long Id { get; set; }
    public long PartyPaymentId { get; set; }
    public long SalesInvoiceId { get; set; }
    public decimal Amount { get; set; }

    public PartyPayment? Payment { get; set; }
}

public enum VoucherKind
{
    Income = 1,
    Expense = 2,
}

/// <summary>
/// Money in or out that is not a customer bill or a collection against one — scrap sales,
/// commission, rent, petrol, repairs. Deliberately not tied to any party: this is the shop's own
/// income and expense, and there is no supplier ledger in this application.
/// </summary>
public class Voucher
{
    public long Id { get; set; }
    public int CompanyId { get; set; }

    /// <summary>"INC/2026-27/00001" or "EXP/2026-27/00001".</summary>
    public string VoucherNumber { get; set; } = "";

    public VoucherKind Kind { get; set; }
    public string Category { get; set; } = "";
    public string? Description { get; set; }

    public decimal Amount { get; set; }

    /// <summary>Cash or Upi only — this system has no card payment.</summary>
    public PaymentMode Mode { get; set; } = PaymentMode.Cash;

    public DateTime VoucherDateUtc { get; set; } = DateTime.UtcNow;

    public bool IsReversed { get; set; }
    public DateTime? ReversedAtUtc { get; set; }
    public string? ReversalReason { get; set; }
    public int? ReversedByUserId { get; set; }

    public int? UserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Product
{
    public int Id { get; set; }
    public int CompanyId { get; set; }

    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Uppercased, punctuation-stripped name used for fast type-ahead search.</summary>
    public string SearchKey { get; set; } = "";
    public string? ShortName { get; set; }

    /// <summary>
    /// Short number the counter types to find goods the manufacturer never barcoded — loose
    /// mixture, local farsan, anything repacked in the shop. Counts 1, 2, 3… so it is quick to
    /// say aloud and quick to type.
    ///
    /// Null when the product carries a real barcode: scanning it is already the fast path, and
    /// a second identifier would only be one more thing to keep unique.
    /// </summary>
    public int? InternalNumber { get; set; }

    public int? BrandId { get; set; }
    public int? CategoryId { get; set; }
    public int? SupplierId { get; set; }

    public string? HsnCode { get; set; }
    /// <summary>Total GST percentage, e.g. 12 or 18. Split into CGST+SGST or charged as IGST.</summary>
    public decimal GstRate { get; set; }
    /// <summary>Compensation cess percentage, e.g. 12 on aerated drinks.</summary>
    public decimal CessRate { get; set; }

    public int UomId { get; set; }
    /// <summary>True for loose farsan/namkeen sold by weight; quantity accepts decimals.</summary>
    public bool IsWeighed { get; set; }

    public decimal PurchasePrice { get; set; }
    public decimal Mrp { get; set; }
    public decimal RetailPrice { get; set; }
    public decimal WholesalePrice { get; set; }
    public decimal FeriwalaPrice { get; set; }

    /// <summary>When true the tier prices already contain GST and tax is back-calculated from them.</summary>
    public bool IsPriceInclusiveOfTax { get; set; } = true;

    public decimal ReorderLevel { get; set; }
    public string? ShelfLocation { get; set; }
    public string? ImagePath { get; set; }

    /// <summary>Transliterated product name in Tamil, entered via AI Transliterate or manually.</summary>
    public string? NameTamil { get; set; }
    /// <summary>Transliterated product name in Hindi, entered via AI Transliterate or manually.</summary>
    public string? NameHindi { get; set; }

    /// <summary>
    /// Returns the product name in the requested language, falling back to the English
    /// <see cref="Name"/> when no translation has been entered.
    /// </summary>
    public string GetLocalizedName(string languageCode) => languageCode switch
    {
        "ta" => string.IsNullOrWhiteSpace(NameTamil) ? Name : NameTamil,
        "hi" => string.IsNullOrWhiteSpace(NameHindi) ? Name : NameHindi,
        _ => Name,
    };

    public bool TrackBatches { get; set; }
    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public Brand? Brand { get; set; }
    public Category? Category { get; set; }
    public Uom? Uom { get; set; }
    public List<ProductBarcode> Barcodes { get; set; } = new();
}

/// <summary>
/// A product can carry several barcodes — the pouch, the display box and the case each scan
/// differently, so <see cref="QuantityPerScan"/> lets one scan add a whole box.
/// </summary>
public class ProductBarcode
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Barcode { get; set; } = "";
    public decimal QuantityPerScan { get; set; } = 1m;
    public bool IsPrimary { get; set; }

    public Product? Product { get; set; }
}

public class Batch
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string BatchNo { get; set; } = "";
    public DateOnly? ManufactureDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public decimal PurchasePrice { get; set; }
    public decimal Mrp { get; set; }

    public Product? Product { get; set; }
}
