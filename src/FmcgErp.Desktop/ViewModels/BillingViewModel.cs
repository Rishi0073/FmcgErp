using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Sales;
using FmcgErp.Data;
using FmcgErp.Companion.Shared;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Text.Json;
using System.Windows;

namespace FmcgErp.Desktop.ViewModels;

/// <summary>
/// The billing screen. Holds every open bill tab and the shared search box above them.
///
/// The guiding rule throughout is that nothing may block a sale: an unknown product becomes a
/// Quick Sale, a product with no barcode gets a generated one, and stock is never a gate.
/// </summary>
public partial class BillingViewModel : ObservableObject
{
    private readonly IProductLookupService _lookup;
    private readonly IPricingService _pricing;
    private readonly IBillingService _billing;
    private readonly IPrintService _print;
    private readonly IDialogService _dialogs;
    private readonly ISessionService _session;
    private readonly IAppSettings _settings;
    private readonly IHeldBillService _heldBills;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly WifiBillingServer? _wifiServer;

    public string ServerIPAddress => _wifiServer?.LocalIpAddress ?? "";

    private CancellationTokenSource? _searchCts;

    public BillingViewModel(
        IProductLookupService lookup,
        IPricingService pricing,
        IBillingService billing,
        IPrintService print,
        IDialogService dialogs,
        ISessionService session,
        IAppSettings settings,
        IHeldBillService heldBills,
        IDbContextFactory<AppDbContext> dbFactory,
        WifiBillingServer? wifiServer = null)   // null in tests: the server opens a network port
    {
        _heldBills = heldBills;
        _lookup = lookup;
        _pricing = pricing;
        _billing = billing;
        _print = print;
        _dialogs = dialogs;
        _session = session;
        _settings = settings;
        _dbFactory = dbFactory;
        _wifiServer = wifiServer;

        if (_wifiServer is not null) _wifiServer.MessageReceived += OnBluetoothMessageReceived;

        NewBill();
    }

    public ObservableCollection<BillTabViewModel> Tabs { get; } = new();
    public ObservableCollection<ProductLookup> SearchResults { get; } = new();
    public ObservableCollection<Party> Customers { get; } = new();

    [ObservableProperty] private BillTabViewModel? _activeTab;

    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private bool _isSearchOpen;
    [ObservableProperty] private ProductLookup? _selectedSearchResult;

    [ObservableProperty] private bool _isQuickSaleOpen;
    [ObservableProperty] private string _quickSaleName = "";
    [ObservableProperty] private string _quickSalePrice = "";
    [ObservableProperty] private string _quickSaleQuantity = "1";

    [ObservableProperty] private bool _isBusy;

    public bool IsGstEnabled => _session.IsGstEnabled;
    public bool CanCloseTab => Tabs.Count > 1;

    public int CompanyId => _session.CompanyId;
    public int WarehouseId => _session.WarehouseId;

    // ───────────────────────── held bills ─────────────────────────

    public IEnumerable<BillTabViewModel> HeldBills => Tabs.Where(t => t.IsHeld);
    public int HeldCount => Tabs.Count(t => t.IsHeld);
    public bool HasHeldBills => HeldCount > 0;

    public string HeldLabel => HeldCount == 1 ? "1 bill waiting" : $"{HeldCount} bills waiting";

    [ObservableProperty] private bool _isHeldPanelOpen;

    [RelayCommand]
    private void ToggleHeldPanel()
    {
        RefreshHeld();
        IsHeldPanelOpen = HasHeldBills && !IsHeldPanelOpen;
    }

    /// <summary>Brings a parked bill back to the front.</summary>
    [RelayCommand]
    public void ResumeBill(BillTabViewModel? tab)
    {
        if (tab is null) return;

        tab.Status = BillStatus.Draft;
        ActiveTab = tab;
        IsHeldPanelOpen = false;
        RefreshHeld();

        // The parked copy has served its purpose; the live tab is the bill again. Its session id
        // is kept so re-holding overwrites the same row instead of accumulating copies.
        _ = ReleaseParkedCopyAsync(tab);
    }

    private async Task ReleaseParkedCopyAsync(BillTabViewModel tab)
    {
        if (tab.HeldSessionId is not Guid session) return;

        try
        {
            await _heldBills.DeleteAsync(_session.CompanyId, session);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not clear the parked copy of a resumed bill");
        }
    }

    private void RefreshHeld()
    {
        OnPropertyChanged(nameof(HeldBills));
        OnPropertyChanged(nameof(HeldCount));
        OnPropertyChanged(nameof(HasHeldBills));
        OnPropertyChanged(nameof(HeldLabel));
    }

    // ───────────────────────── visual quick billing ─────────────────────────

    public sealed record VisualCategoryOption(int? Id, string Name);

    public IReadOnlyList<string> VisualFilters { get; } = ["No Barcode", "All Products", "Favorites"];

    /// <summary>Reloads the category strip after one is added, renamed or hidden.</summary>
    public async Task RefreshCategoriesAsync()
    {
        var selected = SelectedVisualCategory?.Id;

        VisualCategories.Clear();
        await LoadVisualCategoriesAsync();

        if (selected is int id)
        {
            SelectedVisualCategory =
                VisualCategories.FirstOrDefault(c => c.Id == id) ?? VisualCategories.FirstOrDefault();
        }
    }

    public ObservableCollection<ProductLookup> VisualProducts { get; } = new();
    public ObservableCollection<VisualCategoryOption> VisualCategories { get; } = new();

    [ObservableProperty] private bool _isVisualMode;
    [ObservableProperty] private string _visualFilter = "No Barcode";
    [ObservableProperty] private VisualCategoryOption? _selectedVisualCategory;
    [ObservableProperty] private bool _isVisualBusy;

    partial void OnVisualFilterChanged(string value) => _ = LoadVisualProductsAsync();
    partial void OnSelectedVisualCategoryChanged(VisualCategoryOption? value) => _ = LoadVisualProductsAsync();

    /// <summary>F11 and the toggle button both land here, so they can never drift apart.</summary>
    [RelayCommand]
    public void ToggleVisualMode()
    {
        IsVisualMode = !IsVisualMode;

        if (IsVisualMode)
        {
            // The inline Quick Sale row shares screen space with the tile grid, so switching
            // in closes it rather than leaving a hidden-but-open row behind.
            IsQuickSaleOpen = false;
            CloseSearch();
            _ = EnterVisualModeAsync();
        }
    }

    private async Task EnterVisualModeAsync()
    {
        if (VisualCategories.Count == 0) await LoadVisualCategoriesAsync();
        await LoadVisualProductsAsync();
    }

    private async Task LoadVisualCategoriesAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var categories = await db.Categories
                .AsNoTracking()
                .Where(c => c.CompanyId == _session.CompanyId && c.IsActive)
                .OrderBy(c => c.Name)
                .Select(c => new VisualCategoryOption(c.Id, c.Name))
                .ToListAsync();

            VisualCategories.Clear();
            VisualCategories.Add(new VisualCategoryOption(null, "ALL"));
            foreach (var c in categories) VisualCategories.Add(c);
            SelectedVisualCategory = VisualCategories[0];
        }
        catch (Exception ex)
        {
            // A missing category list must never block the grid itself from loading.
            Log.Warning(ex, "Could not load Visual Quick Billing categories");
        }
    }

    /// <summary>
    /// Reloads the tile grid for whatever filter and category are currently selected.
    /// No-barcode products lead by default — the mode exists to make exactly those items fast to
    /// bill, since they have no scan shortcut of their own.
    /// </summary>
    public async Task LoadVisualProductsAsync()
    {
        if (_session.CompanyId == 0) return;

        IsVisualBusy = true;
        try
        {
            if (VisualFilter == "Favorites" && _settings.FavoriteProductIds.Count == 0)
            {
                VisualProducts.Clear();
                return;
            }

            IReadOnlyCollection<int>? restrict =
                VisualFilter == "Favorites" ? _settings.FavoriteProductIds : null;

            var results = await _lookup.BrowseAsync(
                _session.CompanyId, _session.WarehouseId,
                noBarcodeOnly: VisualFilter == "No Barcode",
                categoryId: SelectedVisualCategory?.Id,
                restrictToIds: restrict);

            VisualProducts.Clear();
            foreach (var product in results) VisualProducts.Add(product);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load Visual Quick Billing products");
        }
        finally
        {
            IsVisualBusy = false;
        }
    }

    /// <summary>One click, straight onto the current bill — no barcode, no search, no dialog.</summary>
    public void AddFromVisualTile(ProductLookup product) => AddProduct(product, 1m);

    public bool IsFavorite(int productId) => _settings.FavoriteProductIds.Contains(productId);

    public async Task ToggleFavoriteAsync(int productId)
    {
        await _settings.ToggleFavoriteProductAsync(productId);
        if (VisualFilter == "Favorites") await LoadVisualProductsAsync();
    }

    // ───────────────────────── last sold price ─────────────────────────

    /// <summary>
    /// What the selected customer last paid for the selected line. Internal only: it tells the
    /// cashier whether the rate on screen matches what this shop was charged last time, and it
    /// never reaches the printed bill.
    /// </summary>
    [ObservableProperty] private string? _lastSoldHint;

    public bool HasLastSoldHint => !string.IsNullOrEmpty(LastSoldHint);

    partial void OnLastSoldHintChanged(string? value) =>
        OnPropertyChanged(nameof(HasLastSoldHint));

    /// <summary>The rate behind the hint, so the cashier can take it in one click if they want it.</summary>
    [ObservableProperty] private decimal? _lastSoldPrice;

    /// <summary>
    /// Applies the price this customer last paid to the selected line. A deliberate act — the
    /// hint alone never changes a rate, because last time is not automatically this time.
    /// </summary>
    [RelayCommand]
    public void UseLastPrice()
    {
        if (ActiveTab?.SelectedLine is not { } line) return;
        if (LastSoldPrice is not decimal price || price <= 0m) return;

        line.UnitPrice = price;
        ActiveTab.Recalculate();
    }

    public async Task RefreshLastSoldPriceAsync(ISalesHistoryService history)
    {
        var tab = ActiveTab;
        var line = tab?.SelectedLine;

        if (tab?.Customer is null || line?.ProductId is not int productId)
        {
            LastSoldHint = null;
            LastSoldPrice = null;
            return;
        }

        try
        {
            var last = await history.GetLastSoldPriceAsync(
                _session.CompanyId, tab.Customer.Id, productId);

            // Never bought before is a real answer, and a blank hint says it better than a
            // misleading figure would.
            LastSoldPrice = last?.UnitPrice;
            LastSoldHint = last is null
                ? null
                : $"Last sold to {tab.Customer.Name} at ₹{last.UnitPrice:N2} " +
                  $"on {last.SoldAtUtc.ToLocalTime():dd MMM}";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the last sold price");
            LastSoldHint = null;
            LastSoldPrice = null;
        }
    }

    // ───────────────────────── repeat a bill ─────────────────────────

    /// <summary>
    /// Copies a past bill's items onto a brand-new tab at today's prices. The original is only
    /// read, never touched.
    /// </summary>
    public async Task RepeatBillAsync(
        ISalesHistoryService history, long invoiceId, Party? customer)
    {
        var lines = await history.GetLinesForRepeatAsync(invoiceId);
        if (lines.Count == 0) return;

        NewBill();
        var tab = ActiveTab!;
        if (customer is not null) tab.Customer = customer;

        var missing = new List<string>();

        foreach (var line in lines)
        {
            if (line.ProductId is int productId)
            {
                var product = await _lookup.GetByIdAsync(
                    _session.CompanyId, _session.WarehouseId, productId);

                if (product is null)
                {
                    missing.Add(line.Name);
                    continue;
                }

                // Today's tier price, not the one on the old bill.
                var rate = _pricing.GetUnitPrice(ToProduct(product), tab.PriceTier);
                tab.Add(new BillLineViewModel(product, line.Quantity, rate));
            }
            else
            {
                // A Quick Sale line has no product to re-price, so it carries its old rate.
                tab.Add(new BillLineViewModel(line.Name, line.PreviousUnitPrice, line.Quantity));
            }
        }

        await RefreshCustomerDuesAsync();

        StatusMessage = missing.Count == 0
            ? $"Repeated {lines.Count} item(s) at today's prices."
            : $"Repeated {lines.Count - missing.Count} item(s). " +
              $"Skipped, no longer in the catalogue: {string.Join(", ", missing)}";
    }

    public IReadOnlyList<PriceTier> PriceTiers { get; } =
        [PriceTier.Retail, PriceTier.Wholesale, PriceTier.Feriwala];

    public sealed record QuickQuantity(string Label, decimal Amount);

    /// <summary>
    /// Shortcuts that add to the selected line. Wholesale goes out in tens and dozens, so the
    /// run continues past 10 to 20 and 50 rather than stopping where retail would.
    /// </summary>
    public IReadOnlyList<QuickQuantity> QuickQuantities { get; } =
    [
        new("+1", 1m), new("+2", 2m), new("+3", 3m), new("+4", 4m), new("+5", 5m),
        new("+6", 6m), new("+7", 7m), new("+8", 8m), new("+9", 9m), new("+10", 10m),
        new("+20", 20m), new("+50", 50m),
    ];

    /// <summary>
    /// Adds to the selected line's quantity. Purely additive — the quantity column stays
    /// editable and these never replace what the cashier typed.
    /// </summary>
    public void BumpQuantity(decimal amount)
    {
        var line = ActiveTab?.SelectedLine ?? ActiveTab?.Lines.LastOrDefault();
        if (line is null) return;

        line.Quantity += amount;
        ActiveTab!.SelectedLine = line;
    }

    /// <summary>
    /// Pushes the rate on the selected line onto the product as its new saved price.
    /// Deliberately explicit: editing a bill never changes the catalogue by itself.
    /// </summary>
    public async Task<bool> UpdateDefaultPriceAsync(IProductService products)
    {
        var line = ActiveTab?.SelectedLine;
        if (line?.ProductId is not int productId || ActiveTab is null) return false;

        if (!_dialogs.Confirm(
                $"Save ₹{line.UnitPrice:N2} as the {ActiveTab.PriceTier} price for " +
                $"{line.Name}?\n\nThis changes the product for every future bill.",
                "Update default price"))
        {
            return false;
        }

        try
        {
            await products.UpdateDefaultPriceAsync(productId, ActiveTab.PriceTier, line.UnitPrice);
            StatusMessage = $"{line.Name} — {ActiveTab.PriceTier} price is now {line.UnitPrice:N2}";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not update the default price for product {Id}", productId);
            _dialogs.Error($"The price could not be saved.\n\n{ex.Message}");
            return false;
        }
    }

    [ObservableProperty] private string _statusMessage = "";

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

        // Bills parked before the last shutdown come back as held tabs. Done once: the guard
        // stops a second visit to the billing screen duplicating them.
        if (!_restoredHeldBills)
        {
            _restoredHeldBills = true;
            await RestoreHeldBillsAsync();
        }
    }

    private bool _restoredHeldBills;

    /// <summary>
    /// Wipes every trace of whichever shop was open before so switching shops or signing out
    /// cannot leave a previous session's bill on screen.
    /// </summary>
    public void ResetForNewSession()
    {
        Tabs.Clear();
        Customers.Clear();
        SearchResults.Clear();
        StatusMessage = "";
        _restoredHeldBills = false;
        NewBill();
    }

    // ───────────────────────── price tier ─────────────────────────

    /// <summary>
    /// Cycles the selected line between the product's three stored prices. Per line, not per
    /// bill: a shop occasionally gets one item at a different band, and the rest of the bill
    /// should not move with it. Nothing here touches the product's saved prices.
    /// </summary>
    [RelayCommand]
    public async Task CycleLinePriceTierAsync()
    {
        var line = ActiveTab?.SelectedLine;
        if (line?.ProductId is not int productId) return;

        var product = await _lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, productId);
        if (product is null) return;

        // Wholesale → Retail → Feriwala → Wholesale, starting from whichever the current rate
        // matches; an edited rate that matches none of them starts the cycle at Wholesale.
        var next = line.PriceTier switch
        {
            PriceTier.Wholesale => PriceTier.Retail,
            PriceTier.Retail => PriceTier.Feriwala,
            _ => PriceTier.Wholesale,
        };

        line.UnitPrice = _pricing.GetUnitPrice(ToProduct(product), next);
        line.PriceTier = next;
        ActiveTab!.Recalculate();

        LineTierHint = $"{next} rate applied to {line.DisplayName}";
    }

    /// <summary>Tells the cashier which band the selected line is now on. Never printed.</summary>
    [ObservableProperty] private string? _lineTierHint;

    public bool HasLineTierHint => !string.IsNullOrEmpty(LineTierHint);

    partial void OnLineTierHintChanged(string? value) =>
        OnPropertyChanged(nameof(HasLineTierHint));

    // ───────────────────────── tabs ─────────────────────────

    /// <summary>
    /// The languages a bill can be printed in, for the counter's per-bill picker. The shop's
    /// Settings value only decides which one a new tab opens on — the cashier can change it for
    /// this customer without changing anything for the next.
    /// </summary>
    public IReadOnlyList<BillLanguageOption> BillLanguages { get; } = new[]
    {
        new BillLanguageOption("en", "English"),
        new BillLanguageOption("hi", "हिंदी"),
        new BillLanguageOption("ta", "தமிழ்"),
    };

    [RelayCommand]
    public void NewBill()
    {
        var tab = new BillTabViewModel(
            _session.IsGstEnabled, _session.Company?.StateCode ?? "",
            _settings.ScanIncrementsQuantity,
            Tr.ResolveCode(_settings.PrintLanguageCode));

        Tabs.Add(tab);
        ActiveTab = tab;
        OnPropertyChanged(nameof(CanCloseTab));
    }

    /// <summary>
    /// Closes a tab. Confirmation is asked only when real work would be lost — an empty or
    /// already-completed bill just closes.
    /// </summary>
    [RelayCommand]
    public void CloseBill(BillTabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null) return;

        var hasUnsavedWork = !tab.IsEmpty && tab.Status is BillStatus.Draft or BillStatus.Held;
        if (hasUnsavedWork
            && !_dialogs.Confirm($"Discard {tab.Title} with {tab.ItemCount} item(s)?", "Close bill"))
        {
            return;
        }

        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);

        // Never leave the counter with no bill open.
        if (Tabs.Count == 0) NewBill();
        else if (ActiveTab == tab) ActiveTab = Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];

        OnPropertyChanged(nameof(CanCloseTab));
    }

    [RelayCommand]
    private void NextBill() => CycleTab(1);

    [RelayCommand]
    private void PreviousBill() => CycleTab(-1);

    private void CycleTab(int delta)
    {
        if (ActiveTab is null || Tabs.Count < 2) return;

        var index = (Tabs.IndexOf(ActiveTab) + delta + Tabs.Count) % Tabs.Count;
        ActiveTab = Tabs[index];
    }

    /// <summary>Parks the current bill and opens a fresh one for the next customer.</summary>
    [RelayCommand]
    private async Task HoldBillAsync()
    {
        if (ActiveTab is null || ActiveTab.IsEmpty) return;

        var tab = ActiveTab;
        tab.Status = BillStatus.Held;
        tab.HeldAtUtc = DateTime.UtcNow;

        // Parked to the database as well as the tab strip, so the order survives the application
        // being closed with a customer still waiting on it.
        try
        {
            var draft = tab.ToDraft(_session.CompanyId, _session.WarehouseId, _session.User?.Id);
            tab.HeldSessionId = await _heldBills.HoldAsync(
                _session.CompanyId, draft, tab.HeldSessionId, _session.User?.Id);
        }
        catch (Exception ex)
        {
            // The tab is still held on screen; only the crash-proofing failed.
            Log.Error(ex, "Could not persist the held bill");
        }

        NewBill();
        RefreshHeld();
    }

    /// <summary>
    /// Brings back bills parked before the application was last closed. Called once at startup;
    /// each becomes a held tab exactly as it was left.
    /// </summary>
    public async Task RestoreHeldBillsAsync()
    {
        if (_session.CompanyId == 0) return;

        try
        {
            var parked = await _heldBills.GetHeldAsync(_session.CompanyId);

            foreach (var summary in parked)
            {
                var stored = await _heldBills.GetAsync(_session.CompanyId, summary.SessionId);
                if (stored is null) continue;

                var tab = new BillTabViewModel(
                    _session.IsGstEnabled,
                    _session.Company?.StateCode ?? "",
                    _settings.ScanIncrementsQuantity,
                    Tr.ResolveCode(_settings.PrintLanguageCode))
                {
                    Status = BillStatus.Held,
                    HeldAtUtc = stored.HeldAtUtc,
                    HeldSessionId = stored.SessionId,
                    PriceTier = stored.PriceTier,
                    Customer = Customers.FirstOrDefault(c => c.Id == stored.CustomerId),
                };

                foreach (var line in stored.Lines)
                {
                    tab.Add(line.ProductId is null
                        ? new BillLineViewModel(line.ProductName, line.UnitPrice, line.Quantity)
                        : BillLineViewModel.Restored(line));
                }

                Tabs.Add(tab);
            }

            RefreshHeld();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not restore held bills");
        }
    }

    /// <summary>Discards a parked bill for good, on the cashier's explicit say-so.</summary>
    public async Task DeleteHeldBillAsync(BillTabViewModel tab)
    {
        try
        {
            if (tab.HeldSessionId is Guid session)
                await _heldBills.DeleteAsync(_session.CompanyId, session);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not delete the held bill");
        }

        Tabs.Remove(tab);
        if (Tabs.Count == 0) NewBill();
        else if (ReferenceEquals(ActiveTab, tab)) ActiveTab = Tabs[0];

        IsHeldPanelOpen = false;
        RefreshHeld();
    }

    [RelayCommand]
    private void ClearBill()
    {
        if (ActiveTab is null || ActiveTab.IsEmpty) return;
        if (!_dialogs.Confirm("Remove every item from this bill?", "Clear bill")) return;

        ActiveTab.Clear();
    }

    [RelayCommand]
    private void RemoveLine(BillLineViewModel? line)
    {
        line ??= ActiveTab?.SelectedLine;
        if (ActiveTab is null || line is null) return;

        ActiveTab.Remove(line);
    }

    // ───────────────────────── search ─────────────────────────

    /// <summary>
    /// Checks if the input is a quick sale shorthand like "300 2" (price 300, quantity 2).
    /// Single numbers like "300" return false so they don't produce accidental quick sales.
    /// </summary>
    public static bool TryParseQuickSale(string? input, out decimal price, out decimal quantity)
    {
        price = 0m;
        quantity = 0m;

        if (string.IsNullOrWhiteSpace(input)) return false;

        var trimmed = input.Trim();

        // Must be space-separated: e.g. "300 2", "300 2.5", "50.5 3"
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            if ((decimal.TryParse(parts[0], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var p) || decimal.TryParse(parts[0], out p)) &&
                (decimal.TryParse(parts[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var q) || decimal.TryParse(parts[1], out q)))
            {
                if (p > 0m && q > 0m)
                {
                    price = p;
                    quantity = q;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Directly adds a Quick Sale item by price and quantity (e.g. from the "300 2" search shorthand).
    /// </summary>
    public void AddQuickSaleDirect(decimal price, decimal quantity, string? name = null)
    {
        if (ActiveTab is null || price <= 0m || quantity <= 0m) return;
        var itemName = string.IsNullOrWhiteSpace(name) ? Tr.Get("Billing_QuickSale") : name.Trim();
        ActiveTab.Add(new BillLineViewModel(itemName, price, quantity));
    }

    /// <summary>
    /// Enter in the search box. A barcode match is added instantly; anything else falls through
    /// to a name search, so the cashier never has to tell the box which one they meant.
    /// </summary>
    [RelayCommand]
    private async Task SubmitScanAsync()
    {
        var text = ScanText.Trim();
        if (text.Length == 0) return;

        // A fresh attempt clears whatever the last one said.
        UnknownScanCode = null;

        // Quick Sale shorthand: e.g. "300 2" -> price 300, quantity 2
        if (TryParseQuickSale(text, out var qsPrice, out var qsQty))
        {
            AddQuickSaleDirect(qsPrice, qsQty);
            ResetSearch();
            return;
        }

        // "3*" before a code adds three of it — the usual counter shorthand.
        var quantity = 1m;
        var star = text.IndexOf('*');
        if (star > 0 && decimal.TryParse(text[..star], out var typed) && typed > 0m)
        {
            quantity = typed;
            text = text[(star + 1)..].Trim();
        }

        if (text.Length == 0) return;

        var product = await _lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, text);

        if (product is not null)
        {
            AddProduct(product, product.QuantityPerScan * quantity, BillLineOrigin.Barcode);
            ResetSearch();
            return;
        }

        var results = await _lookup.SearchAsync(
            _session.CompanyId, _session.WarehouseId, text, 30);
        ShowResults(results);

        if (SearchResults.Count == 1)
        {
            AddProduct(SearchResults[0], quantity);
            ResetSearch();
            return;
        }

        // Nothing matched at all. A scanner fires and moves on, so this must not block the
        // counter with a dialog — the cashier is told inline and the next scan still works.
        if (SearchResults.Count == 0) ShowUnknownScan(text);
    }

    // ───────────────────────── unknown barcode ─────────────────────────

    /// <summary>The code that matched nothing, so the banner can offer to look it up or add it.</summary>
    [ObservableProperty] private string? _unknownScanCode;

    public bool HasUnknownScan => !string.IsNullOrEmpty(UnknownScanCode);

    partial void OnUnknownScanCodeChanged(string? value) =>
        OnPropertyChanged(nameof(HasUnknownScan));

    private void ShowUnknownScan(string code) => UnknownScanCode = code;

    [RelayCommand]
    public void DismissUnknownScan() => UnknownScanCode = null;

    partial void OnScanTextChanged(string value)
    {
        // Debounced type-ahead. A scanner delivers the whole code in milliseconds and ends with
        // Enter, so this path only ever runs for a human typing.
        _searchCts?.Cancel();

        var trimmed = value.Trim();

        // If user is typing Quick Sale shorthand like "300 2", suppress product search popup
        if (TryParseQuickSale(trimmed, out _, out _))
        {
            CloseSearch();
            return;
        }

        if (trimmed.Length < 2)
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
                await Task.Delay(150, cts.Token);
                if (cts.Token.IsCancellationRequested) return;

                var results = await _lookup.SearchAsync(
                    _session.CompanyId, _session.WarehouseId, value.Trim(), 30, cts.Token);

                if (cts.Token.IsCancellationRequested) return;

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!cts.Token.IsCancellationRequested) ShowResults(results);
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a later keystroke.
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Product search failed for {Query}", value);
            }
        });
    }

    private void ShowResults(IReadOnlyList<ProductLookup> results)
    {
        SearchResults.Clear();
        foreach (var r in results) SearchResults.Add(r);

        IsSearchOpen = SearchResults.Count > 0;
        SelectedSearchResult = SearchResults.FirstOrDefault();
    }

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        SearchResults.Clear();
    }

    private void ResetSearch()
    {
        ScanText = "";
        CloseSearch();
    }

    /// <summary>Adds whatever is highlighted in the results list. One keystroke, no dialog.</summary>
    [RelayCommand]
    public void AddSelectedSearchResult()
    {
        if (SelectedSearchResult is null) return;

        AddProduct(SelectedSearchResult, 1m);
        ResetSearch();
    }

    public void AddProduct(ProductLookup product, decimal quantity,
        BillLineOrigin origin = BillLineOrigin.Catalog)
    {
        if (ActiveTab is null) return;
        if (quantity <= 0m) quantity = 1m;

        var rate = _pricing.GetUnitPrice(ToProduct(product), ActiveTab.PriceTier);
        ActiveTab.Add(new BillLineViewModel(product, quantity, rate, origin));
    }

    // ───────────────────────── quick sale ─────────────────────────

    [RelayCommand]
    private void OpenQuickSale()
    {
        QuickSaleName = "";
        QuickSalePrice = "";
        QuickSaleQuantity = "1";
        IsQuickSaleOpen = true;
    }

    [RelayCommand]
    private void CloseQuickSale() => IsQuickSaleOpen = false;

    /// <summary>
    /// Adds a Quick Sale item to the current bill. Price and quantity are the only requirements —
    /// the name is optional and nothing is written to the catalogue.
    /// </summary>
    [RelayCommand]
    public void AddQuickSale()
    {
        if (ActiveTab is null) return;

        if (!decimal.TryParse(QuickSalePrice, out var price) || price <= 0m)
        {
            _dialogs.Warn("Enter a price for the item.", "Quick Sale");
            return;
        }

        if (!decimal.TryParse(QuickSaleQuantity, out var quantity) || quantity <= 0m)
        {
            _dialogs.Warn("Enter a quantity.", "Quick Sale");
            return;
        }

        ActiveTab.Add(new BillLineViewModel(QuickSaleName, price, quantity));

        QuickSaleName = "";
        QuickSalePrice = "";
        QuickSaleQuantity = "1";
        IsQuickSaleOpen = false;
    }

    // ───────────────────────── customer ─────────────────────────

    partial void OnActiveTabChanged(BillTabViewModel? oldValue, BillTabViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.BillChanged -= OnActiveTabBillChanged;
        }

        if (newValue != null)
        {
            newValue.BillChanged += OnActiveTabBillChanged;
        }

        foreach (var tab in Tabs) tab.IsActive = ReferenceEquals(tab, newValue);
        CloseSearch();
        
        SyncToCompanion();
    }

    private void OnActiveTabBillChanged(object? sender, EventArgs e)
    {
        SyncToCompanion();
    }

    private void SyncToCompanion()
    {
        if (_wifiServer is null || !_wifiServer.IsConnected || ActiveTab == null) return;

        var payload = new BillUpdatePayload
        {
            Version = ActiveTab.Version,
            Total = ActiveTab.Total,
            Items = ActiveTab.Lines.Select(l => new BillItemDto
            {
                Id = l.ProductId?.ToString() ?? l.Name, // Using name if ProductId is null
                Name = l.Name,
                Price = l.UnitPrice,
                Quantity = l.Quantity,
                Total = l.LineTotal,
                IsSelected = ReferenceEquals(ActiveTab.SelectedLine, l)
            }).ToList(),
            TotalQuantity = (int)ActiveTab.TotalQuantity
        };

        _ = _wifiServer.SendMessageAsync(MessageTypes.BillUpdate, payload);
    }

    private async void OnBluetoothMessageReceived(object? sender, BluetoothMessage message)
    {
        await Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            if (ActiveTab == null && message.Type != MessageTypes.ImportBill) return;

            try
            {
                switch (message.Type)
                {
                    case MessageTypes.ScanProduct:
                        var scanDto = JsonSerializer.Deserialize<ScanProductPayload>(message.Payload);
                        if (scanDto != null && scanDto.Version == ActiveTab.Version)
                        {
                            if (!string.IsNullOrEmpty(scanDto.Barcode))
                            {
                                ScanText = scanDto.Barcode;
                                await SubmitScanAsync();
                            }
                        }
                        break;
                    case MessageTypes.UpdateQuantity:
                        var qDto = JsonSerializer.Deserialize<UpdateQuantityPayload>(message.Payload);
                        if (qDto != null && qDto.Version == ActiveTab.Version)
                        {
                            var line = ActiveTab.Lines.FirstOrDefault(l => (l.ProductId?.ToString() ?? l.Name) == qDto.ItemId);
                            if (line != null)
                            {
                                line.Quantity = qDto.Quantity;
                                ActiveTab.Recalculate();
                            }
                        }
                        break;
                    case MessageTypes.UpdatePrice:
                        var pDto = JsonSerializer.Deserialize<UpdatePricePayload>(message.Payload);
                        if (pDto != null && pDto.Version == ActiveTab.Version)
                        {
                            var line = ActiveTab.Lines.FirstOrDefault(l => (l.ProductId?.ToString() ?? l.Name) == pDto.ItemId);
                            if (line != null)
                            {
                                line.UnitPrice = pDto.Price;
                                ActiveTab.Recalculate();
                            }
                        }
                        break;
                    case MessageTypes.RemoveItem:
                        var rmDto = JsonSerializer.Deserialize<RemoveItemPayload>(message.Payload);
                        if (rmDto != null && rmDto.Version == ActiveTab.Version)
                        {
                            var line = ActiveTab.Lines.FirstOrDefault(l => (l.ProductId?.ToString() ?? l.Name) == rmDto.ItemId);
                            if (line != null)
                            {
                                ActiveTab.Remove(line);
                            }
                        }
                        break;
                    case MessageTypes.SelectItem:
                        var selDto = JsonSerializer.Deserialize<SelectItemPayload>(message.Payload);
                        if (selDto != null)
                        {
                            var line = ActiveTab.Lines.FirstOrDefault(l => (l.ProductId?.ToString() ?? l.Name) == selDto.ItemId);
                            if (line != null)
                            {
                                ActiveTab.SelectedLine = line;
                                SyncToCompanion();
                            }
                        }
                        break;
                    case MessageTypes.ImportBill:
                        var importDto = JsonSerializer.Deserialize<ImportBillPayload>(message.Payload);
                        if (importDto != null)
                        {
                            await HandleImportBillAsync(importDto);
                        }
                        break;
                    case MessageTypes.PrintBill:
                        var printDto = JsonSerializer.Deserialize<PrintBillPayload>(message.Payload);
                        if (printDto?.SalesInvoiceId is long invoiceId)
                        {
                            await PrintAllCopiesAsync(invoiceId);
                        }
                        else if (ActiveTab?.SavedInvoiceId is long tabInvoiceId)
                        {
                            await PrintAllCopiesAsync(tabInvoiceId);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error processing bluetooth message");
            }
        });
    }

    private async Task HandleImportBillAsync(ImportBillPayload importDto)
    {
        if (ActiveTab == null || !ActiveTab.IsEmpty)
        {
            NewBill();
        }

        if (ActiveTab == null) return;

        if (!string.IsNullOrWhiteSpace(importDto.CustomerName))
        {
            var party = Customers.FirstOrDefault(c =>
                c.Name.Equals(importDto.CustomerName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(importDto.CustomerPhone) && c.Mobile == importDto.CustomerPhone.Trim()));
            ActiveTab.Customer = party ?? new Party
            {
                CompanyId = _session.CompanyId,
                Type = PartyType.Customer,
                Name = importDto.CustomerName.Trim(),
                Mobile = importDto.CustomerPhone?.Trim() ?? "",
            };
        }

        foreach (var item in importDto.Items)
        {
            ProductLookup? product = null;
            if (!string.IsNullOrWhiteSpace(item.Barcode))
            {
                product = await _lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, item.Barcode);
            }
            if (product == null && !string.IsNullOrWhiteSpace(item.Name))
            {
                var searchResults = await _lookup.SearchAsync(_session.CompanyId, _session.WarehouseId, item.Name, 1);
                product = searchResults.FirstOrDefault();
            }

            decimal qty = item.Quantity > 0m ? item.Quantity : 1m;
            if (product != null)
            {
                decimal rate = item.Price > 0m ? item.Price : product.WholesalePrice;
                ActiveTab.Add(new BillLineViewModel(product, qty, rate, BillLineOrigin.Catalog));
            }
            else
            {
                ActiveTab.Add(new BillLineViewModel(item.Name, item.Price, qty));
            }
        }

        ActiveTab.Recalculate();
        SyncToCompanion();

        if (importDto.AutoPrint && !ActiveTab.IsEmpty)
        {
            var payments = new List<BillDraftPayment>();
            decimal billTotal = ActiveTab.Total;
            if (importDto.CashAmount > 0m)
                payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = importDto.CashAmount });
            if (importDto.OnlineAmount > 0m)
                payments.Add(new BillDraftPayment { Mode = PaymentMode.Upi, Amount = importDto.OnlineAmount });
            if (importDto.CreditAmount > 0m)
                payments.Add(new BillDraftPayment { Mode = PaymentMode.Credit, Amount = importDto.CreditAmount });

            if (payments.Count == 0)
            {
                payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = billTotal });
            }

            var invoice = await CheckoutAsync(payments);
            if (invoice != null)
            {
                bool printed = await PrintAllCopiesAsync(invoice.Id);
                if (_wifiServer != null && _wifiServer.IsConnected)
                {
                    _ = _wifiServer.SendMessageAsync(MessageTypes.ImportSuccess, new ImportSuccessPayload
                    {
                        Message = $"Bill {invoice.InvoiceNumber} saved and printed on PC!",
                        InvoiceNumber = invoice.InvoiceNumber,
                        InvoiceId = invoice.Id,
                        Printed = printed
                    });
                }
                return;
            }
        }

        if (_wifiServer != null && _wifiServer.IsConnected)
        {
            _ = _wifiServer.SendMessageAsync(MessageTypes.ImportSuccess, new ImportSuccessPayload
            {
                Message = $"Bill imported to PC counter with {importDto.Items.Count} items.",
                Printed = false
            });
        }
    }

    /// <summary>
    /// Refreshes what the selected customer already owes.
    ///
    /// Read live rather than taken from the Party loaded at startup, because that copy goes
    /// stale the moment a bill is saved — and a stale due figure is worse than none.
    /// </summary>
    public async Task RefreshCustomerDuesAsync()
    {
        if (ActiveTab is null) return;

        if (ActiveTab.Customer is null)
        {
            ActiveTab.CustomerOutstanding = 0m;
            return;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            ActiveTab.CustomerOutstanding = await db.Parties
                .Where(p => p.Id == ActiveTab.Customer.Id)
                .Select(p => p.OutstandingBalance)
                .FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not read dues for customer {Id}", ActiveTab.Customer.Id);
            ActiveTab.CustomerOutstanding = 0m;
        }
    }

    /// <summary>Re-prices the open bill when the tier changes, leaving edited rates behind.</summary>
    public async Task RepriceActiveTabAsync()
    {
        if (ActiveTab is null) return;

        var rates = new Dictionary<int, decimal>();
        foreach (var line in ActiveTab.Lines.Where(l => l.ProductId is not null))
        {
            var id = line.ProductId!.Value;
            if (rates.ContainsKey(id)) continue;

            var product = await _lookup.GetByIdAsync(
                _session.CompanyId, _session.WarehouseId, id);
            if (product is not null)
                rates[id] = _pricing.GetUnitPrice(ToProduct(product), ActiveTab.PriceTier);
        }

        ActiveTab.Reprice(id => rates.TryGetValue(id, out var rate) ? rate : null);
    }

    /// <summary>
    /// Composes the active bill exactly as a save would, but writes nothing.
    /// </summary>
    public SalesInvoice? BuildDraftPreview(IReadOnlyList<BillDraftPayment> payments)
    {
        if (ActiveTab is null || ActiveTab.IsEmpty) return null;

        var draft = ActiveTab.ToDraft(_session.CompanyId, _session.WarehouseId, _session.User?.Id);
        draft.Payments = payments.ToList();

        return _billing.BuildPreview(draft);
    }

    /// <summary>Prints a not-yet-saved draft bill.</summary>
    public async Task<bool> PrintDraftAsync(SalesInvoice draftInvoice, bool? printUpiQr = null)
    {
        if (_session.Company is null) return false;

        try
        {
            return await _print.PrintAsync(
                _session.Company, draftInvoice, "PREVIEW — NOT A BILL", default, printUpiQr);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Printing the draft bill failed");
            _dialogs.Warn($"The draft could not be printed.\n\n{ex.Message}", "Printing failed");
            return false;
        }
    }

    // ───────────────────────── checkout ─────────────────────────

    /// <summary>Saves the active bill against the given tenders and marks the tab completed.</summary>
    public async Task<SalesInvoice?> CheckoutAsync(IReadOnlyList<BillDraftPayment> payments)
    {
        if (ActiveTab is null || ActiveTab.IsEmpty || IsBusy) return null;

        IsBusy = true;
        try
        {
            var draft = ActiveTab.ToDraft(
                _session.CompanyId, _session.WarehouseId, _session.User?.Id);

            // The tender has to travel with the draft. Without this the bill saves as fully
            // unpaid however much the customer actually handed over, and every cash sale looks
            // like credit.
            draft.Payments = payments.ToList();

            var invoice = await _billing.SaveAsync(draft);

            ActiveTab.Status = BillStatus.Completed;
            ActiveTab.SavedInvoiceId = invoice.Id;
            ActiveTab.SavedInvoiceNumber = invoice.InvoiceNumber;

            Log.Information("Bill {Number} saved for {Total}",
                invoice.InvoiceNumber, invoice.GrandTotal);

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
    /// Prints a saved bill. Failures are reported but never thrown: the invoice is already
    /// committed and can always be reprinted. Returns whether anything actually went out —
    /// used by the completion screen to show "Printed successfully".
    /// </summary>
    public async Task<bool> PrintAsync(long invoiceId, string? copyLabel, bool? printUpiQr = null)
    {
        try
        {
            var (company, invoice) = await LoadForPrintAsync(invoiceId);
            if (company is null || invoice is null) return false;

            if (!await _print.PrintAsync(company, invoice, copyLabel, default, printUpiQr))
            {
                var path = await _print.SavePdfAsync(company, invoice, default, printUpiQr);
                _dialogs.Info(
                    $"No thermal printer is configured, so the bill was saved as a PDF:\n\n{path}",
                    "Printed to PDF");
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Printing invoice {Id} failed", invoiceId);
            _dialogs.Warn(
                $"The bill is saved, but printing failed.\n\n{ex.Message}", "Printing failed");
            return false;
        }
    }

    /// <summary>
    /// Prints every copy the owner has configured (customer + office, however many are set up).
    /// Used for both "Print 2 copies" and "Reprint" — a reprint means the same full set again.
    /// </summary>
    public async Task<bool> PrintAllCopiesAsync(long invoiceId, bool? printUpiQr = null)
    {
        try
        {
            var (company, invoice) = await LoadForPrintAsync(invoiceId);
            if (company is null || invoice is null) return false;

            if (!await _print.PrintCopiesAsync(company, invoice, default, printUpiQr))
            {
                var path = await _print.SavePdfAsync(company, invoice, default, printUpiQr);
                _dialogs.Info(
                    $"No thermal printer is configured, so the bill was saved as a PDF:\n\n{path}",
                    "Printed to PDF");
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Printing invoice {Id} failed", invoiceId);
            _dialogs.Warn(
                $"The bill is saved, but printing failed.\n\n{ex.Message}", "Printing failed");
            return false;
        }
    }

    /// <summary>
    /// Prints the configured copies straight after payment, when the owner has asked for that.
    /// Silent on failure — the buttons on the completion screen remain the fallback.
    /// </summary>
    public async Task<bool> AutoPrintIfEnabledAsync(long invoiceId)
    {
        if (!_settings.AutoPrintAfterPayment) return false;

        try
        {
            var (company, invoice) = await LoadForPrintAsync(invoiceId);
            if (company is null || invoice is null) return false;

            return await _print.PrintCopiesAsync(company, invoice);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Auto-print of invoice {Id} failed", invoiceId);
            return false;
        }
    }

    /// <summary>Whether the till is set to print without asking, so the completion screen can skip straight past the print buttons.</summary>
    public bool AutoPrintAfterPayment => _settings.AutoPrintAfterPayment;

    /// <summary>Whether the "Print UPI QR" tick starts on.</summary>
    public bool PrintUpiQrByDefault => _settings.PrintUpiQrByDefault;

    /// <summary>False when no UPI ID is configured, so the QR option is not offered at all.</summary>
    public bool HasUpiId => !string.IsNullOrWhiteSpace(_settings.UpiId);

    /// <summary>What a scan-to-pay code on this bill would ask the customer to send.</summary>
    public decimal UpiQrAmountFor(SalesInvoice invoice) => PrintService.UpiQrAmount(invoice);

    /// <summary>
    /// The receipt exactly as the configured printer would lay it out, for the on-screen
    /// preview. Null for A4, which opens as a PDF rather than rendering as receipt text.
    /// </summary>
    public string? BuildReceiptPreview(
        SalesInvoice invoice, string? copyLabel = null, bool? printUpiQr = null)
    {
        if (_settings.Format == PaperFormat.A4) return null;
        if (_session.Company is null) return null;

        return _print.PreviewText(
            _session.Company, invoice, _settings.Format, copyLabel, printUpiQr);
    }

    private async Task<(Company?, SalesInvoice?)> LoadForPrintAsync(long invoiceId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.Id == invoiceId);

        return (_session.Company, invoice);
    }

    /// <summary>Closes a completed tab and opens a clean one for the next customer.</summary>
    public void FinishActiveBill()
    {
        if (ActiveTab is null) return;

        if (Tabs.Count == 1)
        {
            Tabs.Remove(ActiveTab);
            NewBill();
        }
        else
        {
            CloseBill(ActiveTab);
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
