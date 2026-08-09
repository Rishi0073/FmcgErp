using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

public partial class PosViewModel : ObservableObject
{
    private readonly IProductLookupService _lookup;
    private readonly IPricingService _pricing;
    private readonly IBillingService _billing;
    private readonly IPrintService _print;
    private readonly IDialogService _dialogs;
    private readonly IQuantityPrompt _quantityPrompt;
    private readonly ISessionService _session;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    private CancellationTokenSource? _searchCts;

    public PosViewModel(
        IProductLookupService lookup,
        IPricingService pricing,
        IBillingService billing,
        IPrintService print,
        IDialogService dialogs,
        IQuantityPrompt quantityPrompt,
        ISessionService session,
        IDbContextFactory<AppDbContext> dbFactory)
    {
        _lookup = lookup;
        _pricing = pricing;
        _billing = billing;
        _print = print;
        _dialogs = dialogs;
        _quantityPrompt = quantityPrompt;
        _session = session;
        _dbFactory = dbFactory;

        Lines.CollectionChanged += OnLinesChanged;
    }

    public ObservableCollection<BillLineViewModel> Lines { get; } = new();
    public ObservableCollection<ProductLookup> SearchResults { get; } = new();
    public ObservableCollection<Party> Customers { get; } = new();

    /// <summary>Text the scanner types into, or the cashier searches with.</summary>
    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private bool _isSearchOpen;
    [ObservableProperty] private ProductLookup? _selectedSearchResult;
    [ObservableProperty] private BillLineViewModel? _selectedLine;

    [ObservableProperty] private PriceTier _priceTier = PriceTier.Retail;
    [ObservableProperty] private Party? _customer;
    [ObservableProperty] private decimal _billDiscount;
    [ObservableProperty] private string _statusMessage = "Scan a barcode or type to search.";
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private decimal _taxableTotal;
    [ObservableProperty] private decimal _cgstTotal;
    [ObservableProperty] private decimal _sgstTotal;
    [ObservableProperty] private decimal _igstTotal;
    [ObservableProperty] private decimal _cessTotal;
    [ObservableProperty] private decimal _discountTotal;
    [ObservableProperty] private decimal _roundOff;
    [ObservableProperty] private decimal _grandTotal;

    public int ItemCount => Lines.Count;
    public decimal TotalQuantity => Lines.Sum(l => l.Quantity);
    public bool IsIntraState =>
        string.IsNullOrWhiteSpace(Customer?.StateCode)
        || Customer.StateCode == _session.Company?.StateCode;

    public string CompanyName => _session.Company?.Name ?? "";
    public string UserName => _session.User?.FullName ?? "";
    public string WarehouseName => _session.Warehouse?.Name ?? "";

    /// <summary>Drives whether the GST columns and tax rows appear at all.</summary>
    public bool IsGstEnabled => _session.IsGstEnabled;

    public IReadOnlyList<PriceTier> PriceTiers { get; } =
        [PriceTier.Retail, PriceTier.Wholesale, PriceTier.Feriwala];

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var parties = await db.Parties
            .AsNoTracking()
            .Where(p => p.CompanyId == _session.CompanyId && p.IsActive
                        && p.Type != PartyType.Supplier)
            .OrderBy(p => p.Name)
            .ToListAsync();

        Customers.Clear();
        foreach (var party in parties) Customers.Add(party);

        Recalculate();
    }

    /// <summary>
    /// Handles Enter in the scan box. A barcode match is added straight away; anything else
    /// falls through to a name search so the cashier never has to switch modes.
    /// </summary>
    [RelayCommand]
    private async Task SubmitScanAsync()
    {
        var text = ScanText.Trim();
        if (text.Length == 0) return;

        // "3*" prefix multiplies the next scan, the standard supermarket shorthand.
        decimal multiplier = 1m;
        var starIndex = text.IndexOf('*');
        if (starIndex > 0 && decimal.TryParse(text[..starIndex], out var parsed) && parsed > 0m)
        {
            multiplier = parsed;
            text = text[(starIndex + 1)..].Trim();
        }

        if (text.Length == 0) return;

        var product = await _lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, text);

        if (product is not null)
        {
            // A scan is meant to be instant, so it adds straight away — except for loose goods,
            // where the weight has to come off the scale before there is anything to bill.
            if (product.IsWeighed)
                AddProductWithPrompt(product, product.QuantityPerScan * multiplier);
            else
                AddProduct(product, product.QuantityPerScan * multiplier);

            ScanText = "";
            CloseSearch();
            return;
        }

        await SearchAsync(text);

        if (SearchResults.Count == 1)
        {
            AddProductWithPrompt(SearchResults[0], multiplier);
            ScanText = "";
            CloseSearch();
        }
        else if (SearchResults.Count == 0)
        {
            StatusMessage = $"No product matches '{text}'.";
        }
    }

    partial void OnScanTextChanged(string value)
    {
        // Debounced type-ahead. A barcode scanner types the whole code in a few milliseconds and
        // ends with Enter, so this only ever fires for a human typing a name.
        _searchCts?.Cancel();

        if (value.Trim().Length < 2)
        {
            CloseSearch();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, cts.Token);
                if (cts.Token.IsCancellationRequested) return;

                var results = await _lookup.SearchAsync(
                    _session.CompanyId, _session.WarehouseId, value.Trim(), 30, cts.Token);

                if (cts.Token.IsCancellationRequested) return;

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (cts.Token.IsCancellationRequested) return;
                    ShowResults(results);
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer keystroke — nothing to do.
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Product search failed for {Query}", value);
            }
        });
    }

    private async Task SearchAsync(string query)
    {
        var results = await _lookup.SearchAsync(
            _session.CompanyId, _session.WarehouseId, query, 30);
        ShowResults(results);
    }

    private void ShowResults(IReadOnlyList<ProductLookup> results)
    {
        SearchResults.Clear();
        foreach (var r in results) SearchResults.Add(r);

        IsSearchOpen = SearchResults.Count > 0;
        SelectedSearchResult = SearchResults.FirstOrDefault();
    }

    [RelayCommand]
    private void CloseSearch()
    {
        IsSearchOpen = false;
        SearchResults.Clear();
    }

    /// <summary>Picking a product from the search list always asks how many before adding.</summary>
    [RelayCommand]
    private void AddSelectedSearchResult()
    {
        if (SelectedSearchResult is null) return;

        var product = SelectedSearchResult;

        // Close first: the popup sits over the bill grid, and leaving it open would put it in
        // front of the quantity dialog.
        ScanText = "";
        CloseSearch();

        AddProductWithPrompt(product);
    }

    /// <summary>Asks for quantity and rate, then adds the line if the cashier confirms.</summary>
    public void AddProductWithPrompt(ProductLookup product, decimal initialQuantity = 1m)
    {
        if (initialQuantity <= 0m) initialQuantity = 1m;

        var suggested = _pricing.GetUnitPrice(ToProduct(product), PriceTier);
        var result = _quantityPrompt.Ask(product, suggested, initialQuantity);

        if (!result.Confirmed) return;

        AddProduct(product, result.Quantity, result.UnitPrice);
    }

    /// <summary>
    /// Adds a product, merging into an existing row when the same item is scanned twice — the
    /// bill stays short and the customer sees one line per product rather than one per beep.
    /// </summary>
    public void AddProduct(ProductLookup product, decimal quantity, decimal? unitPriceOverride = null)
    {
        if (quantity <= 0m) quantity = 1m;

        var unitPrice = unitPriceOverride ?? _pricing.GetUnitPrice(ToProduct(product), PriceTier);
        var existing = Lines.FirstOrDefault(
            l => l.ProductId == product.Id && l.UnitPrice == unitPrice && l.DiscountValue == 0m);

        if (existing is not null && !product.IsWeighed)
        {
            existing.Quantity += quantity;
        }
        else
        {
            var line = new BillLineViewModel(product, quantity, unitPrice);
            line.PropertyChanged += OnLinePropertyChanged;
            Lines.Add(line);
            SelectedLine = line;
        }

        StatusMessage = $"{product.Name} — {quantity:0.###} {product.UomCode}";
        Recalculate();
    }

    [RelayCommand]
    private void RemoveSelectedLine()
    {
        if (SelectedLine is null) return;

        SelectedLine.PropertyChanged -= OnLinePropertyChanged;
        Lines.Remove(SelectedLine);
        Recalculate();
    }

    [RelayCommand]
    private void ClearBill()
    {
        if (Lines.Count > 0 && !_dialogs.Confirm("Discard this bill and start a new one?"))
            return;

        StartNewBill();
    }

    private void StartNewBill()
    {
        foreach (var line in Lines) line.PropertyChanged -= OnLinePropertyChanged;

        Lines.Clear();
        BillDiscount = 0m;
        Customer = null;
        PriceTier = PriceTier.Retail;
        ScanText = "";
        CloseSearch();
        Recalculate();
        StatusMessage = "New bill. Scan a barcode or type to search.";
    }

    partial void OnPriceTierChanged(PriceTier value) => RepriceAllLines();

    partial void OnCustomerChanged(Party? value)
    {
        if (value is not null) PriceTier = value.PriceTier;

        // A buyer in another state flips the whole bill from CGST+SGST to IGST.
        OnPropertyChanged(nameof(IsIntraState));
        Recalculate();
    }

    partial void OnBillDiscountChanged(decimal value) => Recalculate();

    /// <summary>Re-applies tier pricing to every line, leaving manually edited rates alone.</summary>
    private async void RepriceAllLines()
    {
        foreach (var line in Lines)
        {
            var product = await _lookup.GetByIdAsync(
                _session.CompanyId, _session.WarehouseId, line.ProductId);
            if (product is null) continue;

            line.UnitPrice = _pricing.GetUnitPrice(ToProduct(product), PriceTier);
        }

        Recalculate();
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(TotalQuantity));
    }

    private void OnLinePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Only the inputs to the calculator should trigger a recalculation; echoing the outputs
        // back in would loop forever.
        if (e.PropertyName is nameof(BillLineViewModel.Quantity)
            or nameof(BillLineViewModel.UnitPrice)
            or nameof(BillLineViewModel.DiscountValue)
            or nameof(BillLineViewModel.DiscountType))
        {
            Recalculate();
        }
    }

    public void Recalculate()
    {
        var totals = InvoiceCalculator.Compute(
            Lines.ToArray(), BillDiscount, IsIntraState, IsGstEnabled);

        for (var i = 0; i < Lines.Count && i < totals.Lines.Count; i++)
        {
            var line = Lines[i];
            var calc = totals.Lines[i];

            line.TaxableAmount = calc.Tax.Taxable;
            line.TaxAmount = calc.Tax.TotalGst + calc.Tax.Cess;
            line.LineTotal = calc.LineTotal;
        }

        TaxableTotal = totals.Taxable;
        CgstTotal = totals.Cgst;
        SgstTotal = totals.Sgst;
        IgstTotal = totals.Igst;
        CessTotal = totals.Cess;
        DiscountTotal = totals.TotalDiscount;
        RoundOff = totals.RoundOff;
        GrandTotal = totals.GrandTotal;

        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(TotalQuantity));
    }

    /// <summary>Saves the bill against a single tender and prints it.</summary>
    public async Task<SalesInvoice?> CheckoutAsync(
        IReadOnlyList<BillDraftPayment> payments, bool print)
    {
        if (Lines.Count == 0)
        {
            _dialogs.Warn("Add at least one item before saving the bill.");
            return null;
        }

        if (IsBusy) return null;
        IsBusy = true;

        try
        {
            var draft = new BillDraft
            {
                CompanyId = _session.CompanyId,
                WarehouseId = _session.WarehouseId,
                UserId = _session.User?.Id,
                CustomerId = Customer?.Id,
                CustomerName = Customer?.Name ?? "Cash Customer",
                CustomerMobile = Customer?.Mobile,
                CustomerGstin = Customer?.Gstin,
                CustomerStateCode = Customer?.StateCode,
                PriceTier = PriceTier,
                IsIntraState = IsIntraState,
                ApplyGst = IsGstEnabled,
                BillDiscountAmount = BillDiscount,
                Payments = payments.ToList(),
                Lines = Lines.Select(l => new BillDraftLine
                {
                    ProductId = l.ProductId,
                    ProductName = l.ProductName,
                    HsnCode = l.HsnCode,
                    UomCode = l.UomCode,
                    Quantity = l.Quantity,
                    UnitPrice = l.UnitPrice,
                    Mrp = l.Mrp,
                    CostPrice = l.CostPrice,
                    DiscountType = l.DiscountType,
                    DiscountValue = l.DiscountValue,
                    GstRate = l.GstRate,
                    CessRate = l.CessRate,
                    IsPriceInclusiveOfTax = l.IsPriceInclusiveOfTax,
                }).ToList(),
            };

            var invoice = await _billing.SaveAsync(draft);

            StatusMessage = $"Saved {invoice.InvoiceNumber} — {invoice.GrandTotal:0.00}";
            Log.Information("Bill {Number} saved for {Total}",
                invoice.InvoiceNumber, invoice.GrandTotal);

            if (print && _session.Company is not null)
                await TryPrintAsync(_session.Company, invoice);

            StartNewBill();
            return invoice;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save bill");
            _dialogs.Error($"The bill could not be saved.\n\n{ex.Message}");
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Printing must never lose a saved bill, so a printer failure is reported but swallowed —
    /// the invoice is already committed and can be reprinted from the sales list.
    /// </summary>
    private async Task TryPrintAsync(Company company, SalesInvoice invoice)
    {
        try
        {
            var printed = await _print.PrintThermalAsync(company, invoice);
            if (!printed)
            {
                var path = await _print.SavePdfAsync(company, invoice);
                StatusMessage = $"Saved {invoice.InvoiceNumber}. No thermal printer set — PDF at {path}";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Printing {Invoice} failed", invoice.InvoiceNumber);
            _dialogs.Warn(
                $"Bill {invoice.InvoiceNumber} was saved, but printing failed.\n\n{ex.Message}\n\n" +
                "You can reprint it from the sales list.");
        }
    }

    private static Product ToProduct(ProductLookup p) => new()
    {
        Id = p.Id,
        Mrp = p.Mrp,
        RetailPrice = p.RetailPrice,
        WholesalePrice = p.WholesalePrice,
        FeriwalaPrice = p.FeriwalaPrice,
    };
}
