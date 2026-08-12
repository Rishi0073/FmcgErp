namespace FmcgErp.Domain;

/// <summary>A party is a customer, a supplier, or a feriwala (route vendor who takes stock on consignment).</summary>
public enum PartyType
{
    Customer = 1,
    Supplier = 2,
    Feriwala = 3,
}

/// <summary>Which price column on the product is used when the line is added to a bill.</summary>
public enum PriceTier
{
    Retail = 1,
    Wholesale = 2,
    Feriwala = 3,
}

/// <summary>
/// How a line reached the bill. Kept so the counter's own records can tell a scanned sale from a
/// hand-typed one; it is never printed on the customer's copy, which shows only name, price,
/// quantity and total.
/// </summary>
public enum BillLineOrigin
{
    /// <summary>Catalogue product added from the search results.</summary>
    Catalog = 0,

    /// <summary>Catalogue product identified by a scanned or typed barcode.</summary>
    Barcode = 1,

    /// <summary>Uncatalogued item entered through Quick Sale with no name.</summary>
    QuickSale = 2,

    /// <summary>Uncatalogued item entered by hand with a name — a notebook, a one-off.</summary>
    DirectSale = 3,
}

public enum PaymentMode
{
    Cash = 1,
    Upi = 2,
    Card = 3,
    Credit = 4,
    Cheque = 5,
    BankTransfer = 6,
}

/// <summary>Every quantity change in the system is written to the stock ledger with one of these reasons.</summary>
public enum StockMovementType
{
    OpeningStock = 1,
    Purchase = 2,
    PurchaseReturn = 3,
    Sale = 4,
    SaleReturn = 5,
    TransferIn = 6,
    TransferOut = 7,
    Damage = 8,
    Expiry = 9,
    Adjustment = 10,
    FeriwalaIssue = 11,
    FeriwalaReturn = 12,
    FeriwalaDamage = 13,
    FeriwalaMissing = 14,
}

public enum InvoiceStatus
{
    Draft = 0,
    Completed = 1,
    Cancelled = 2,
}

/// <summary>Unit-of-measure family. Weight units allow fractional quantities (farsan sold per kg/gram).</summary>
public enum UomType
{
    Unit = 1,
    Weight = 2,
}

public enum UserRole
{
    Owner = 1,
    Admin = 2,
    Manager = 3,
    Cashier = 4,
    WarehouseStaff = 5,
}

public enum DiscountType
{
    None = 0,
    Percent = 1,
    Amount = 2,
}
