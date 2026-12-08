using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.ViewModels;

public enum BillStatus
{
    Draft,
    Held,
    Completed,
    Cancelled,
}

/// <summary>
/// One choice in the counter's per-bill language picker. The label is deliberately written in the
/// language's own script — "தமிழ்", not "Tamil" — so it reads correctly whichever language the
/// screen itself is in, and needs no translating.
/// </summary>
public sealed record BillLanguageOption(string Code, string Label);

/// <summary>
/// One open bill — the model behind a single browser-style tab.
///
/// Every tab owns its own lines, customer and totals. Nothing is shared or static, which is what
/// lets the counter park a slow customer on one tab and serve the next on another without the
/// two bills ever bleeding into each other.
/// </summary>
public partial class BillTabViewModel : ObservableObject
{
    private static int _nextSequence = 1;

    public BillTabViewModel(
        bool gstEnabled, string companyStateCode, bool scanIncrementsQuantity = true,
        string billLanguageCode = "en")
    {
        GstEnabled = gstEnabled;
        CompanyStateCode = companyStateCode;
        ScanIncrementsQuantity = scanIncrementsQuantity;
        Sequence = _nextSequence++;

        _billLanguageCode = billLanguageCode;

        Lines.CollectionChanged += OnLinesChanged;
    }

    public int Sequence { get; }
    public bool GstEnabled { get; }
    public string CompanyStateCode { get; }

    /// <summary>
    /// When on, re-scanning an item bumps its quantity instead of adding another row. Wholesale
    /// counters scan the same line dozens of times, and one row per beep would be unreadable.
    /// </summary>
    public bool ScanIncrementsQuantity { get; }

    public ObservableCollection<BillLineViewModel> Lines { get; } = new();

    public event EventHandler? BillChanged;

    [ObservableProperty] private int _version = 1;

    /// <summary>
    /// Whether this is the tab on screen. Kept on the tab rather than compared against the
    /// parent's ActiveTab in a binding, so the tab strip needs no converter and each tab
    /// repaints only when its own flag flips.
    /// </summary>
    [ObservableProperty] private bool _isActive;

    /// <summary>
    /// What this customer already owes, refreshed whenever they are selected. Shown at the till
    /// so the cashier knows about old dues before handing over more goods on credit.
    /// </summary>
    [ObservableProperty] private decimal _customerOutstanding;

    [ObservableProperty] private BillStatus _status = BillStatus.Draft;

    /// <summary>When the bill was parked, so the panel can show how long it has been waiting.</summary>
    [ObservableProperty] private DateTime? _heldAtUtc;

    /// <summary>"5 min" — how long this bill has been waiting.</summary>
    public string WaitingFor
    {
        get
        {
            if (HeldAtUtc is not DateTime held) return "";

            var minutes = (int)(DateTime.UtcNow - held).TotalMinutes;
            return minutes < 1 ? "just now" : minutes < 60 ? $"{minutes} min" : $"{minutes / 60} hr";
        }
    }
    [ObservableProperty] private Party? _customer;
    [ObservableProperty] private PriceTier _priceTier = PriceTier.Retail;
    [ObservableProperty] private BillLineViewModel? _selectedLine;
    [ObservableProperty] private string? _notes;

    /// <summary>
    /// Which language this bill prints in — "en", "hi" or "ta". Per tab, like every other bill
    /// field: one customer can be handed a Tamil receipt while the next gets English, with neither
    /// cart disturbing the other. Seeded from the shop's setting when the tab opens.
    /// </summary>
    [ObservableProperty] private string _billLanguageCode = "en";

    [ObservableProperty] private decimal _total;
    [ObservableProperty] private decimal _taxable;
    [ObservableProperty] private decimal _cgst;
    [ObservableProperty] private decimal _sgst;
    [ObservableProperty] private decimal _igst;
    [ObservableProperty] private decimal _roundOff;

    /// <summary>Set once the bill is saved, so the tab can offer a reprint.</summary>
    [ObservableProperty] private long? _savedInvoiceId;
    [ObservableProperty] private string? _savedInvoiceNumber;

    /// <summary>Tab caption. Falls back to a sequence number until the bill is saved.</summary>
    public string Title => SavedInvoiceNumber is { Length: > 0 } number
        ? ShortNumber(number)
        : $"Bill #{Sequence}";

    public string CustomerLabel => Customer?.Name ?? "Cash Customer";
    public int ItemCount => Lines.Count;

    /// <summary>Every unit on the bill, which is the figure the counter's QTY box shows.</summary>
    public decimal TotalQuantity => Lines.Sum(l => l.Quantity);
    public bool IsEmpty => Lines.Count == 0;

    public bool IsHeld => Status == BillStatus.Held;

    /// <summary>
    /// Identifies this cart's parked copy in the database. Kept across hold/resume cycles so
    /// re-holding replaces the same row rather than leaving a second, diverging copy behind.
    /// </summary>
    public Guid? HeldSessionId { get; set; }
    public bool IsCompleted => Status == BillStatus.Completed;

    /// <summary>True when the selected customer is carrying dues worth warning about.</summary>
    public bool HasCustomerDues => CustomerOutstanding > 0m;

    /// <summary>What they will owe once this bill is added to what they already owe.</summary>
    public decimal OutstandingWithThisBill => CustomerOutstanding + Total;

    partial void OnCustomerOutstandingChanged(decimal value)
    {
        OnPropertyChanged(nameof(HasCustomerDues));
        OnPropertyChanged(nameof(OutstandingWithThisBill));
    }

    /// <summary>
    /// Inter-state supply flips the bill to IGST. Only consulted when GST is switched on.
    /// </summary>
    public bool IsIntraState =>
        string.IsNullOrWhiteSpace(Customer?.StateCode)
        || Customer.StateCode == CompanyStateCode;

    /// <summary>Adds a line, merging a repeat scan of the same item at the same rate.</summary>
    public BillLineViewModel Add(BillLineViewModel line)
    {
        if (ScanIncrementsQuantity && !line.IsQuickSale && !line.IsWeighed)
        {
            var existing = Lines.FirstOrDefault(
                l => l.ProductId == line.ProductId && l.UnitPrice == line.UnitPrice);

            if (existing is not null)
            {
                existing.Quantity += line.Quantity;
                Recalculate();
                SelectedLine = existing;
                return existing;
            }
        }

        line.PropertyChanged += OnLinePropertyChanged;
        Lines.Add(line);
        SelectedLine = line;
        Recalculate();
        return line;
    }

    public void Remove(BillLineViewModel line)
    {
        line.PropertyChanged -= OnLinePropertyChanged;
        Lines.Remove(line);
        Recalculate();
    }

    public void Clear()
    {
        foreach (var line in Lines) line.PropertyChanged -= OnLinePropertyChanged;
        Lines.Clear();
        Recalculate();
    }

    /// <summary>Re-prices every catalogue line after the customer or tier changes.</summary>
    public void Reprice(Func<int, decimal?> rateFor)
    {
        foreach (var line in Lines.Where(l => l.ProductId is not null))
        {
            var rate = rateFor(line.ProductId!.Value);
            if (rate is > 0m) line.UnitPrice = rate.Value;
        }

        Recalculate();
    }

    public void Recalculate()
    {
        var totals = InvoiceCalculator.Compute(
            Lines.ToArray(), billDiscountAmount: 0m, IsIntraState, GstEnabled);

        for (var i = 0; i < Lines.Count && i < totals.Lines.Count; i++)
            Lines[i].LineTotal = totals.Lines[i].LineTotal;

        OnPropertyChanged(nameof(OutstandingWithThisBill));

        Taxable = totals.Taxable;
        Cgst = totals.Cgst;
        Sgst = totals.Sgst;
        Igst = totals.Igst;
        RoundOff = totals.RoundOff;
        Total = totals.GrandTotal;

        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(TotalQuantity));
        OnPropertyChanged(nameof(IsEmpty));

        Version++;
        BillChanged?.Invoke(this, EventArgs.Empty);
    }

    public BillDraft ToDraft(int companyId, int warehouseId, int? userId) => new()
    {
        CompanyId = companyId,
        WarehouseId = warehouseId,
        UserId = userId,
        CustomerId = Customer?.Id,
        CustomerName = Customer?.Name ?? "Cash Customer",
        CustomerMobile = Customer?.Mobile,
        CustomerGstin = Customer?.Gstin,
        CustomerStateCode = Customer?.StateCode,
        PriceTier = PriceTier,
        IsIntraState = IsIntraState,
        ApplyGst = GstEnabled,
        BillDiscountAmount = 0m,
        Notes = Notes,
        PrintLanguageCode = BillLanguageCode,
        Lines = Lines.Select(l => new BillDraftLine
        {
            ProductId = l.ProductId,
            IsQuickSale = l.IsQuickSale,
            Origin = l.Origin,
            // The English name is the document's own record of the item; the two translations ride
            // alongside it so the bill can be reprinted in any language. What the counter happens
            // to be showing (l.Name) is a display concern, not what gets filed.
            ProductName = string.IsNullOrWhiteSpace(l.NameEnglish) ? l.Name : l.NameEnglish,
            ProductNameHindi = l.NameHindi,
            ProductNameTamil = l.NameTamil,
            HsnCode = l.HsnCode,
            UomCode = l.UomCode,
            Quantity = l.Quantity,
            UnitPrice = l.UnitPrice,
            Mrp = l.Mrp,
            CostPrice = l.CostPrice,
            GstRate = l.GstRate,
            CessRate = l.CessRate,
            IsPriceInclusiveOfTax = l.IsPriceInclusiveOfTax,
        }).ToList(),
    };

    partial void OnCustomerChanged(Party? value)
    {
        if (value is not null) PriceTier = value.PriceTier;
        else CustomerOutstanding = 0m;

        OnPropertyChanged(nameof(CustomerLabel));
        OnPropertyChanged(nameof(IsIntraState));
        Recalculate();
    }

    partial void OnStatusChanged(BillStatus value)
    {
        OnPropertyChanged(nameof(IsHeld));
        OnPropertyChanged(nameof(IsCompleted));
    }

    partial void OnSavedInvoiceNumberChanged(string? value) => OnPropertyChanged(nameof(Title));

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Recalculate();
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(TotalQuantity));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnLinePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Only the inputs re-trigger the maths; echoing LineTotal back would loop.
        if (e.PropertyName is nameof(BillLineViewModel.Quantity)
            or nameof(BillLineViewModel.UnitPrice))
        {
            Recalculate();
        }
    }

    /// <summary>"INV/2026-27/00042" is too wide for a tab, so show just the running number.</summary>
    private static string ShortNumber(string invoiceNumber)
    {
        var slash = invoiceNumber.LastIndexOf('/');
        return slash >= 0 ? $"Bill {invoiceNumber[(slash + 1)..].TrimStart('0')}" : invoiceNumber;
    }
}
