using FmcgErp.Domain;

namespace FmcgErp.Core.Billing;

/// <summary>An unsaved bill handed from the POS screen to <see cref="IBillingService"/>.</summary>
public sealed class BillDraft
{
    public int CompanyId { get; set; }
    public int WarehouseId { get; set; }
    public int? UserId { get; set; }

    public int? CustomerId { get; set; }
    public string CustomerName { get; set; } = "Cash Customer";
    public string? CustomerMobile { get; set; }
    public string? CustomerGstin { get; set; }
    public string? CustomerStateCode { get; set; }

    public PriceTier PriceTier { get; set; } = PriceTier.Retail;
    public bool IsIntraState { get; set; } = true;

    /// <summary>Mirrors <c>Company.IsGstEnabled</c>; false bills the whole document tax-free.</summary>
    public bool ApplyGst { get; set; } = true;
    public decimal BillDiscountAmount { get; set; }
    public string? Notes { get; set; }
    public DateTime? InvoiceDateUtc { get; set; }

    public List<BillDraftLine> Lines { get; set; } = new();
    public List<BillDraftPayment> Payments { get; set; } = new();
}

public sealed class BillDraftLine : IBillLineInput
{
    /// <summary>Null for a Quick Sale line, which has no catalogue product behind it.</summary>
    public int? ProductId { get; set; }
    public int? BatchId { get; set; }
    public bool IsQuickSale { get; set; }

    /// <summary>How the line reached the bill. Internal only.</summary>
    public BillLineOrigin Origin { get; set; } = BillLineOrigin.Catalog;

    public string ProductName { get; set; } = "";
    public string? HsnCode { get; set; }
    public string UomCode { get; set; } = "PCS";

    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Mrp { get; set; }
    public decimal CostPrice { get; set; }

    public DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }

    public decimal GstRate { get; set; }
    public decimal CessRate { get; set; }
    public bool IsPriceInclusiveOfTax { get; set; } = true;
}

public sealed class BillDraftPayment
{
    public PaymentMode Mode { get; set; }
    public decimal Amount { get; set; }
    public string? ReferenceNumber { get; set; }
}
