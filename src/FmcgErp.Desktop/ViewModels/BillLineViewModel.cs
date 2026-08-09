using CommunityToolkit.Mvvm.ComponentModel;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.ViewModels;

/// <summary>
/// One row on the bill. It implements <see cref="IBillLineInput"/> so the same calculator that
/// prices the saved invoice also drives the on-screen totals — there is no second implementation
/// of the tax maths to drift out of sync.
/// </summary>
public partial class BillLineViewModel : ObservableObject, IBillLineInput
{
    public BillLineViewModel(ProductLookup product, decimal quantity, decimal unitPrice)
    {
        ProductId = product.Id;
        ProductName = product.Name;
        Sku = product.Sku;
        HsnCode = product.HsnCode;
        UomCode = product.UomCode;
        UomPrecision = product.UomPrecision;
        IsWeighed = product.IsWeighed;
        GstRate = product.GstRate;
        CessRate = product.CessRate;
        IsPriceInclusiveOfTax = product.IsPriceInclusiveOfTax;
        Mrp = product.Mrp;
        CostPrice = product.PurchasePrice;
        StockOnHand = product.StockOnHand;

        _quantity = quantity;
        _unitPrice = unitPrice;
    }

    public int ProductId { get; }
    public string ProductName { get; }
    public string Sku { get; }
    public string? HsnCode { get; }
    public string UomCode { get; }
    public int UomPrecision { get; }
    public bool IsWeighed { get; }
    public decimal GstRate { get; }
    public decimal CessRate { get; }
    public bool IsPriceInclusiveOfTax { get; }
    public decimal Mrp { get; }
    public decimal CostPrice { get; }
    public decimal StockOnHand { get; }

    [ObservableProperty] private decimal _quantity;
    [ObservableProperty] private decimal _unitPrice;
    [ObservableProperty] private DiscountType _discountType = DiscountType.Percent;
    [ObservableProperty] private decimal _discountValue;

    // Filled in by the parent view-model after every recalculation.
    [ObservableProperty] private decimal _taxableAmount;
    [ObservableProperty] private decimal _taxAmount;
    [ObservableProperty] private decimal _lineTotal;

    public string QuantityDisplay => IsWeighed
        ? $"{Quantity:0.###} {UomCode}"
        : $"{Quantity:0} {UomCode}";

    /// <summary>Flags a line that is selling more than the godown says is on hand.</summary>
    public bool IsOverstock => Quantity > StockOnHand;

    partial void OnQuantityChanged(decimal value) => OnPropertyChanged(nameof(QuantityDisplay));
}
