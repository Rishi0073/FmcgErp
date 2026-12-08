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

        NameEnglish = product.Name;
        NameHindi = product.NameHindi;
        NameTamil = product.NameTamil;

        _name = LocalizedForCounter(product.Name, product.NameHindi, product.NameTamil);
        _quantity = quantity;
        _unitPrice = unitPrice;

        SeedValidationBaseline();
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
        NameEnglish = _name;
        _unitPrice = unitPrice;
        _quantity = quantity;

        SeedValidationBaseline();
    }

    /// <summary>
    /// Rebuilds a line from a bill that was parked to the database, keeping the rate exactly as
    /// the cashier left it rather than re-pricing it on the way back in.
    /// </summary>
    public static BillLineViewModel Restored(HeldBillLine line) => new(line);

    private BillLineViewModel(HeldBillLine line)
    {
        Origin = line.Origin;
        ProductId = line.ProductId;
        IsQuickSale = line.IsQuickSale;
        UomCode = line.UomCode;
        IsWeighed = line.IsWeighed;
        HsnCode = line.HsnCode;
        GstRate = line.GstRate;
        CessRate = line.CessRate;
        IsPriceInclusiveOfTax = line.IsPriceInclusiveOfTax;
        CostPrice = line.CostPrice;
        Mrp = line.Mrp;

        NameEnglish = line.ProductName;
        NameHindi = line.ProductNameHindi;
        NameTamil = line.ProductNameTamil;

        // A bill parked in one language and resumed in another reads the way the screen reads
        // now, exactly as a freshly scanned line would.
        _name = LocalizedForCounter(line.ProductName, line.ProductNameHindi, line.ProductNameTamil);

        _quantity = line.Quantity;
        _unitPrice = line.UnitPrice;

        SeedValidationBaseline();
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
    /// The item's name in each language, taken from the catalogue when the line was added. These
    /// are what the bill snapshots, so it can be printed — or reprinted years later — in any of
    /// the three languages. <see cref="Name"/> is only what this screen happens to show now.
    ///
    /// Null translations mean the product has none; the print falls back to the English name.
    /// </summary>
    public string NameEnglish { get; private set; } = "";
    public string? NameHindi { get; private set; }
    public string? NameTamil { get; private set; }

    /// <summary>
    /// What to show the cashier: the translation for the language the screen is in, or the
    /// English name when the product has none.
    /// </summary>
    private static string LocalizedForCounter(string english, string? hindi, string? tamil)
    {
        var translated = FmcgErp.Desktop.Localization.Tr.Instance.CurrentLanguage switch
        {
            FmcgErp.Desktop.Services.DisplayLanguage.Tamil => tamil,
            FmcgErp.Desktop.Services.DisplayLanguage.Hindi => hindi,
            _ => null,
        };

        return string.IsNullOrWhiteSpace(translated) ? english : translated;
    }

    /// <summary>
    /// Editable per bill. Changing it here prices this transaction only; the product's own
    /// price is untouched unless the product itself is edited.
    /// </summary>
    [ObservableProperty] private decimal _unitPrice;

    [ObservableProperty] private decimal _quantity;

    /// <summary>
    /// The last figures that were actually valid. A cell edit producing a negative or
    /// unparseable value falls back to these rather than silently billing at zero.
    ///
    /// Recorded once the new value has been accepted, not before it: reading the outgoing value
    /// on the way in leaves the tracker one edit behind, so a rejected entry reverts to the
    /// figure before last instead of the one on screen.
    /// </summary>
    private decimal _lastValidPrice;
    private decimal _lastValidQuantity = 1m;

    /// <summary>
    /// Called from every constructor. They assign the backing fields directly, which does not run
    /// the change handlers — without this the tracker would still hold zero, and the first
    /// rejected edit would revert to nothing instead of the figure the line was created with.
    /// </summary>
    private void SeedValidationBaseline()
    {
        if (_unitPrice >= 0m) _lastValidPrice = _unitPrice;
        if (_quantity > 0m) _lastValidQuantity = _quantity;
    }

    partial void OnUnitPriceChanged(decimal value)
    {
        if (value >= 0m)
        {
            _lastValidPrice = value;
            PriceError = null;
            return;
        }

        // Reverting re-enters this method with a good value, which clears the message — so the
        // message is set afterwards, or it would never survive to be shown.
        UnitPrice = _lastValidPrice;
        PriceError = "A price cannot be negative.";
    }

    partial void OnQuantityChanged(decimal value)
    {
        if (value > 0m)
        {
            _lastValidQuantity = value;
            PriceError = null;
            return;
        }

        Quantity = _lastValidQuantity > 0m ? _lastValidQuantity : 1m;
        PriceError = "A quantity must be more than zero.";
    }

    /// <summary>Set when an edit was rejected, so the screen can say why.</summary>
    [ObservableProperty] private string? _priceError;

    /// <summary>Set by the parent bill after every recalculation.</summary>
    [ObservableProperty] private decimal _lineTotal;

    /// <summary>
    /// Which of the product's three bands this line's rate came from, so the tier hotkey knows
    /// where it is in the cycle. Internal only — never printed.
    /// </summary>
    public PriceTier PriceTier { get; set; } = PriceTier.Retail;

    // No discount at the line: the counter negotiates by editing the rate instead.
    public DiscountType DiscountType => DiscountType.None;
    public decimal DiscountValue => 0m;

    /// <summary>What the receipt prints when a Quick Sale item was never named.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Item" : Name;

    partial void OnNameChanged(string value)
    {
        // A name the cashier typed is what the customer is being charged for, in whatever language
        // they typed it. Keeping the catalogue's translations would quietly print something else,
        // so the rename replaces all three and the bill reads the same in every language.
        NameEnglish = value;
        NameHindi = null;
        NameTamil = null;

        OnPropertyChanged(nameof(DisplayName));
    }
}
