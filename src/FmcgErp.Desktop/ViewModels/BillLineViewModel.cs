using CommunityToolkit.Mvvm.ComponentModel;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.ViewModels;

/// <summary>
/// One row on the bill: name, price, quantity, total. Nothing else is shown at the counter.
///
/// It implements <see cref="IBillLineInput"/> so the calculator that prices the screen is the
/// same one that prices the saved invoice — there is no second copy of the maths to drift.
/// </summary>
public partial class BillLineViewModel : ObservableObject, IBillLineInput
{
    /// <summary>Line from the catalogue, however it was found.</summary>
    public BillLineViewModel(ProductLookup product, decimal quantity, decimal unitPrice,
        BillLineOrigin origin = BillLineOrigin.Catalog)
    {
        Origin = origin;
        ProductId = product.Id;
        UomCode = product.UomCode;
        IsWeighed = product.IsWeighed;
        HsnCode = product.HsnCode;
        GstRate = product.GstRate;
        CessRate = product.CessRate;
        IsPriceInclusiveOfTax = product.IsPriceInclusiveOfTax;
        CostPrice = product.PurchasePrice;
        Mrp = product.Mrp;

        _name = product.Name;
        _quantity = quantity;
        _unitPrice = unitPrice;
    }

    /// <summary>
    /// Quick Sale line: a price and a quantity, with the name optional. No product, no barcode,
    /// no stock, no category — nothing that could stop the sale going through.
    /// </summary>
    public BillLineViewModel(string? name, decimal unitPrice, decimal quantity)
    {
        IsQuickSale = true;

        // A named one-off is a Direct Sale, an unnamed one a Quick Sale. Both behave
        // identically on the bill; only the shop's own record tells them apart.
        Origin = string.IsNullOrWhiteSpace(name)
            ? BillLineOrigin.QuickSale
            : BillLineOrigin.DirectSale;
        UomCode = "PCS";
        IsPriceInclusiveOfTax = true;

        _name = name?.Trim() ?? "";
        _unitPrice = unitPrice;
        _quantity = quantity;
    }

    public int? ProductId { get; }
    public bool IsQuickSale { get; }

    /// <summary>How this line reached the bill. Internal only — never printed.</summary>
    public BillLineOrigin Origin { get; }
    public string UomCode { get; }
    public bool IsWeighed { get; }
    public string? HsnCode { get; }
    public decimal GstRate { get; }
    public decimal CessRate { get; }
    public bool IsPriceInclusiveOfTax { get; }
    public decimal CostPrice { get; }
    public decimal Mrp { get; }

    /// <summary>Editable at the counter — renaming a line never touches the product record.</summary>
    [ObservableProperty] private string _name;

    /// <summary>
    /// Editable per bill. Changing it here prices this transaction only; the product's own
    /// price is untouched unless the product itself is edited.
    /// </summary>
    [ObservableProperty] private decimal _unitPrice;

    [ObservableProperty] private decimal _quantity;

    /// <summary>Set by the parent bill after every recalculation.</summary>
    [ObservableProperty] private decimal _lineTotal;

    // No discount at the line: the counter negotiates by editing the rate instead.
    public DiscountType DiscountType => DiscountType.None;
    public decimal DiscountValue => 0m;

    /// <summary>What the receipt prints when a Quick Sale item was never named.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Item" : Name;

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(DisplayName));
}
