using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Orders;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

/// <summary>The order in which a printed stack of bills comes out.</summary>
public enum OrderPrintSort { Number, Customer, Time }

/// <summary>One row of the orders list.</summary>
public sealed partial class OrderListItem : ObservableObject
{
    private readonly Action<OrderListItem> _checkChanged;

    public OrderListItem(ChatOrderRow row, Action<OrderListItem> checkChanged)
    {
        _checkChanged = checkChanged;
        Id = row.Id;
        Number = row.Number;
        CustomerText = string.IsNullOrWhiteSpace(row.CustomerName) ? "—" : row.CustomerName!;
        Preview = row.TextPreview;
        ItemCount = row.ItemCount;
        Status = row.Status;
        Message = row.StatusMessage;
        InvoiceNumber = row.InvoiceNumber;
        UpdatedAtUtc = row.UpdatedAtUtc;
    }

    public long Id { get; }
    public int Number { get; }
    public string CustomerText { get; }
    public string Preview { get; }
    public int ItemCount { get; }
    public ChatOrderStatus Status { get; }
    public string? Message { get; }
    public string? InvoiceNumber { get; }
    public DateTime UpdatedAtUtc { get; }

    public string StatusText => OrdersViewModel.StatusLabel(Status);

    [ObservableProperty] private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => _checkChanged(this);
}

/// <summary>One editable line of the order being worked on.</summary>
public sealed partial class OrderLineViewModel : ObservableObject
{
    private readonly Func<int, ProductLookup?> _productById;
    private readonly Action _changed;
    private bool _loading = true;

    public OrderLineViewModel(ChatOrderLine line, Func<int, ProductLookup?> productById, Action changed)
    {
        _productById = productById;
        _changed = changed;

        _sourceText = line.SourceText;
        _name = string.IsNullOrWhiteSpace(line.Name) ? (line.SourceText ?? "") : line.Name;
        _productChoice = line.ProductId ?? 0;
        _quantityText = line.Quantity.ToString("0.##", CultureInfo.InvariantCulture);
        _priceText = line.UnitPrice > 0m ? line.UnitPrice.ToString("0.##", CultureInfo.InvariantCulture) : "";
        _lowConfidence = line.LowConfidence;
        _useMessageName = line.ProductId is null || line.ProductId == 0;
        _loading = false;
    }

    /// <summary>The customer's own words for the item.</summary>
    [ObservableProperty] private string _sourceText;

    [NotifyPropertyChangedFor(nameof(CanSaveAsProduct))]
    [ObservableProperty] private string _name;

    /// <summary>The picked product's id, or 0 for "not one of my products".</summary>
    [ObservableProperty] private int _productChoice;

    [ObservableProperty] private string _quantityText;

    [NotifyPropertyChangedFor(nameof(CanSaveAsProduct))]
    [ObservableProperty] private string _priceText;

    /// <summary>The AI was unsure and nobody has looked yet; any edit counts as having looked.</summary>
    [ObservableProperty] private bool _lowConfidence;

    /// <summary>True when using the message name or a custom item rather than a catalog product.</summary>
    [NotifyPropertyChangedFor(nameof(ToggleLabel), nameof(CanSaveAsProduct))]
    [ObservableProperty] private bool _useMessageName;

    public string ToggleLabel => UseMessageName ? "Use a product" : "Use message name";

    public bool CanSaveAsProduct => UseMessageName && !string.IsNullOrWhiteSpace(Name) && Price > 0m;

    public decimal Quantity => Parse(QuantityText);
    public decimal Price => Parse(PriceText);

    public bool IsComplete =>
        Quantity > 0m && Price > 0m && (ProductChoice != 0 || Name.Trim().Length > 0);

    public bool NeedsAttention => !IsComplete || LowConfidence;

    private static decimal Parse(string s) =>
        decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;

    private void Edited()
    {
        if (_loading) return;
        LowConfidence = false;
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(CanSaveAsProduct));
        _changed();
    }

    partial void OnNameChanged(string value) => Edited();
    partial void OnQuantityTextChanged(string value) => Edited();
    partial void OnPriceTextChanged(string value) => Edited();

    partial void OnProductChoiceChanged(int value)
    {
        if (!_loading)
        {
            if (value != 0 && _productById(value) is { } p)
            {
                Name = p.Name;
                if (Price <= 0m && p.RetailPrice > 0m)
                    PriceText = p.RetailPrice.ToString("0.##", CultureInfo.InvariantCulture);
                UseMessageName = false;
            }
            else if (value == 0)
            {
                UseMessageName = true;
            }
        }

        Edited();
    }

    [RelayCommand]
    private void ToggleMode()
    {
        UseMessageName = !UseMessageName;
        if (UseMessageName)
        {
            ProductChoice = 0;
            if (string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(SourceText))
            {
                Name = SourceText.Trim();
            }
        }
        Edited();
    }

    [RelayCommand]
    private void UseOriginalText()
    {
        if (!string.IsNullOrWhiteSpace(SourceText))
        {
            Name = SourceText.Trim();
            Edited();
        }
    }

    public ChatOrderLineEdit ToEdit() => new(
        ProductChoice == 0 ? null : ProductChoice, Name.Trim(), Quantity, Price, SourceText, LowConfidence);
}

/// <summary>
/// The multi-order workspace: every order is its own saved record you can open, review, confirm
/// into a real bill, and print together with others.
/// </summary>
public sealed partial class OrdersViewModel : ObservableObject
{
    private const int PageSize = 50;
    private const string DefaultEndpoint = "https://kiraai.vn/api/v1";

    private static readonly ProductLookup NoProduct = new() { Id = 0, Name = "— not in my products —" };

    private readonly IChatOrderService _orders;
    private readonly IAppSettings _settings;
    private readonly ISessionService _session;
    private readonly IProductLookupService _lookup;
    private readonly IPrintService _print;
    private readonly IDialogService _dialogs;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IProductService? _products;

    // Ticks live here, not on the rows, so they survive paging, searching and filtering.
    private readonly HashSet<long> _checked = new();

    private IReadOnlyList<ProductLookup> _catalog = Array.Empty<ProductLookup>();
    private Dictionary<int, ProductLookup> _catalogById = new();
    private CancellationTokenSource? _searchDelay;
    private CancellationTokenSource? _batchCts;
    private bool _recovered;
    private bool _loadingRows;
    private bool _suppressDirty;
    private bool _dirty;
    private bool _opening;

    public OrdersViewModel(
        IChatOrderService orders,
        IAppSettings settings,
        ISessionService session,
        IProductLookupService lookup,
        IPrintService print,
        IDialogService dialogs,
        IDbContextFactory<AppDbContext> dbFactory,
        IProductService? products = null)
    {
        _orders = orders;
        _settings = settings;
        _session = session;
        _lookup = lookup;
        _print = print;
        _dialogs = dialogs;
        _dbFactory = dbFactory;
        _products = products;
        CatalogChoices = new[] { NoProduct };
    }

    private int CompanyId => _session.CompanyId;

    public ObservableCollection<OrderListItem> Rows { get; } = new();
    public ObservableCollection<OrderLineViewModel> Lines { get; } = new();

    /// <summary>What the product pickers offer: "not in my products", then the catalogue.</summary>
    public IReadOnlyList<ProductLookup> CatalogChoices { get; private set; }

    public static IReadOnlyList<ChatOrderSort> Sorts { get; } = Enum.GetValues<ChatOrderSort>();
    public static IReadOnlyList<OrderPrintSort> PrintSorts { get; } = Enum.GetValues<OrderPrintSort>();

    // ───────────────────────── list state ─────────────────────────

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _filterKey = "All";
    [ObservableProperty] private ChatOrderSort _sort = ChatOrderSort.Newest;
    [ObservableProperty] private OrderPrintSort _printSort = OrderPrintSort.Number;
    [ObservableProperty] private OrderListItem? _selectedRow;

    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private int _totalRows;

    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private int _draftCount;
    [ObservableProperty] private int _reviewCount;
    [ObservableProperty] private int _readyCount;
    [ObservableProperty] private int _confirmedCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private int _selectedCount;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private string _statusText = "";

    public string PageText
    {
        get
        {
            if (TotalRows == 0) return "No orders";
            var from = PageIndex * PageSize + 1;
            var to = Math.Min(TotalRows, (PageIndex + 1) * PageSize);
            return $"{from}–{to} of {TotalRows}";
        }
    }

    public bool HasPrev => PageIndex > 0;
    public bool HasNext => (PageIndex + 1) * PageSize < TotalRows;
    public bool HasRows => Rows.Count > 0;
    public bool CanUseWorkspace => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanUseWorkspace));

    partial void OnSelectedCountChanged(int value) => OnPropertyChanged(nameof(HasSelection));
    public bool HasSelection => SelectedCount > 0;

    // ───────────────────────── editor state ─────────────────────────

    [NotifyPropertyChangedFor(nameof(HasEditor), nameof(EditTitle))]
    [ObservableProperty] private long? _editId;

    [ObservableProperty] private int _editVersion;

    [NotifyPropertyChangedFor(nameof(EditTitle))]
    [ObservableProperty] private int _editNumber;

    [ObservableProperty] private string _editText = "";
    [ObservableProperty] private string _editCustomerName = "";
    [ObservableProperty] private string _editCustomerPhone = "";
    [ObservableProperty] private string _editMessage = "";
    [ObservableProperty] private string _editInvoiceNumber = "";

    [NotifyPropertyChangedFor(nameof(EditStatusText), nameof(IsReadOnly), nameof(IsEditable),
        nameof(CanConfirm), nameof(IsConfirmed))]
    [ObservableProperty] private ChatOrderStatus _editStatus;

    public bool HasEditor => EditId is not null;
    public string EditTitle => EditId is null ? "" : $"Order {EditNumber}";
    public string EditStatusText => StatusLabel(EditStatus);
    public bool IsConfirmed => EditStatus == ChatOrderStatus.Confirmed;
    public bool IsReadOnly => IsConfirmed;
    public bool IsEditable => HasEditor && !IsConfirmed;
    public bool CanConfirm => EditStatus == ChatOrderStatus.ReadyToConfirm;

    public decimal ItemsTotal => Lines.Sum(l => l.Quantity * l.Price);

    [ObservableProperty] private bool _hasMultiShopInEdit;
    [ObservableProperty] private int _multiShopCountInEdit;
    [ObservableProperty] private string _multiShopHintText = "";

    partial void OnEditTextChanged(string value)
    {
        MarkDirty();
        DetectMultiShop(value);
    }
    partial void OnEditCustomerNameChanged(string value) => MarkDirty();
    partial void OnEditCustomerPhoneChanged(string value) => MarkDirty();

    private void DetectMultiShop(string text)
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(text))
        {
            HasMultiShopInEdit = false;
            MultiShopCountInEdit = 0;
            MultiShopHintText = "";
            return;
        }

        var splits = MultiOrderSplitter.Split(text);
        if (splits.Count > 1)
        {
            HasMultiShopInEdit = true;
            MultiShopCountInEdit = splits.Count;
            var names = splits.Take(3).Select(s => string.IsNullOrWhiteSpace(s.CustomerName) ? "Shop" : s.CustomerName).ToList();
            var suffix = splits.Count > 3 ? $" +{splits.Count - 3} more" : "";
            MultiShopHintText = $"Detected {splits.Count} shops: {string.Join(", ", names)}{suffix}";
        }
        else
        {
            HasMultiShopInEdit = false;
            MultiShopCountInEdit = 0;
            MultiShopHintText = "";
        }
    }

    private void MarkDirty()
    {
        if (!_suppressDirty) _dirty = true;
    }

    private void OnLineChanged()
    {
        MarkDirty();
        OnPropertyChanged(nameof(ItemsTotal));
    }

    public static string StatusLabel(ChatOrderStatus s) => s switch
    {
        ChatOrderStatus.Draft => "Draft",
        ChatOrderStatus.Processing => "Reading…",
        ChatOrderStatus.NeedsReview => "Needs review",
        ChatOrderStatus.ReadyToConfirm => "Ready to confirm",
        ChatOrderStatus.Confirmed => "Confirmed",
        ChatOrderStatus.Failed => "Failed",
        _ => s.ToString(),
    };

    private static ChatOrderStatus? StatusOf(string key) => key switch
    {
        "Draft" => ChatOrderStatus.Draft,
        "Review" => ChatOrderStatus.NeedsReview,
        "Ready" => ChatOrderStatus.ReadyToConfirm,
        "Confirmed" => ChatOrderStatus.Confirmed,
        "Failed" => ChatOrderStatus.Failed,
        _ => null,
    };

    // ───────────────────────── loading ─────────────────────────

    public async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            if (!_recovered)
            {
                await _orders.RecoverInterruptedAsync(CompanyId);
                _recovered = true;
            }

            _catalog = await _lookup.BrowseAsync(
                CompanyId, _session.WarehouseId, false, null, null, 2000);
            _catalogById = _catalog.ToDictionary(p => p.Id);
            CatalogChoices = new[] { NoProduct }.Concat(_catalog).ToList();
            OnPropertyChanged(nameof(CatalogChoices));

            await RefreshAsync();
        });
    }

    private async Task RefreshAsync()
    {
        var counts = await _orders.CountsAsync(CompanyId);
        TotalCount = counts.Total;
        DraftCount = counts.Draft;
        ReviewCount = counts.NeedsReview;
        ReadyCount = counts.ReadyToConfirm;
        ConfirmedCount = counts.Confirmed;
        FailedCount = counts.Failed;

        var page = await QueryPageAsync();
        if (page.Rows.Count == 0 && PageIndex > 0 && page.Total > 0)
        {
            PageIndex = (page.Total - 1) / PageSize;       // the last page, after deleting its only row
            page = await QueryPageAsync();
        }

        _loadingRows = true;
        try
        {
            Rows.Clear();
            foreach (var r in page.Rows)
                Rows.Add(new OrderListItem(r, OnCheckChanged) { IsChecked = _checked.Contains(r.Id) });
        }
        finally
        {
            _loadingRows = false;
        }

        TotalRows = page.Total;
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasPrev));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(HasRows));

        _opening = true;
        try { SelectedRow = Rows.FirstOrDefault(r => r.Id == EditId); }
        finally { _opening = false; }
    }

    private Task<ChatOrderPage> QueryPageAsync() => _orders.ListAsync(
        CompanyId, new ChatOrderQuery(Search, StatusOf(FilterKey), Sort, PageIndex * PageSize, PageSize));

    private void OnCheckChanged(OrderListItem item)
    {
        if (_loadingRows) return;
        if (item.IsChecked) _checked.Add(item.Id); else _checked.Remove(item.Id);
        SelectedCount = _checked.Count;
    }

    private async Task ResetToFirstPageAsync()
    {
        PageIndex = 0;
        await RunAsync(RefreshAsync);
    }

    partial void OnFilterKeyChanged(string value) => _ = ResetToFirstPageAsync();
    partial void OnSortChanged(ChatOrderSort value) => _ = ResetToFirstPageAsync();

    partial void OnSearchChanged(string value)
    {
        // Wait for a pause in typing rather than querying on every keystroke.
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                    () => ResetToFirstPageAsync()).Task.Unwrap();
            }
            catch (OperationCanceledException) { }
        });
    }

    partial void OnSelectedRowChanged(OrderListItem? value)
    {
        if (_opening || value is null || value.Id == EditId) return;
        _ = RunAsync(() => OpenAsync(value.Id));
    }

    [RelayCommand]
    private Task NextPageAsync() => RunAsync(async () => { PageIndex++; await RefreshAsync(); });

    [RelayCommand]
    private Task PrevPageAsync() => RunAsync(async () => { PageIndex = Math.Max(0, PageIndex - 1); await RefreshAsync(); });

    /// <summary>Runs a UI action, turning any failure into a message instead of a crash.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ChatOrderException ex)
        {
            _dialogs.Warn(ex.Message, "Orders");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Orders workspace action failed");
            _dialogs.Error($"Something went wrong.\n\n{ex.Message}");
        }
    }

    // ───────────────────────── opening and editing ─────────────────────────

    private async Task OpenAsync(long id)
    {
        if (!await SaveIfDirtyAsync())
        {
            // Stay on the order being edited rather than silently dropping its changes.
            _opening = true;
            try { SelectedRow = Rows.FirstOrDefault(r => r.Id == EditId); }
            finally { _opening = false; }
            return;
        }

        var order = await _orders.GetAsync(CompanyId, id);
        if (order is null) { ClearEditor(); await RefreshAsync(); return; }
        ApplyOrder(order);
    }

    private void ApplyOrder(ChatOrder o)
    {
        _suppressDirty = true;
        try
        {
            EditId = o.Id;
            EditVersion = o.Version;
            EditNumber = o.Number;
            EditText = o.OriginalText;
            EditCustomerName = o.CustomerName ?? "";
            EditCustomerPhone = o.CustomerPhone ?? "";
            EditStatus = o.Status;
            EditMessage = o.StatusMessage ?? "";
            EditInvoiceNumber = o.InvoiceNumber ?? "";

            Lines.Clear();
            foreach (var l in o.Lines.OrderBy(l => l.SortOrder))
                Lines.Add(new OrderLineViewModel(l, id => _catalogById.GetValueOrDefault(id), OnLineChanged));
        }
        finally
        {
            _suppressDirty = false;
            _dirty = false;
        }

        DetectMultiShop(o.OriginalText);
        OnPropertyChanged(nameof(ItemsTotal));
    }

    private void ClearEditor()
    {
        _suppressDirty = true;
        try
        {
            EditId = null;
            EditText = EditCustomerName = EditCustomerPhone = EditMessage = EditInvoiceNumber = "";
            EditStatus = ChatOrderStatus.Draft;
            Lines.Clear();
        }
        finally
        {
            _suppressDirty = false;
            _dirty = false;
        }

        DetectMultiShop("");
        OnPropertyChanged(nameof(ItemsTotal));
    }

    private ChatOrderEdit BuildEdit() => new(
        EditId!.Value, EditVersion, EditText, EditCustomerName, EditCustomerPhone,
        Lines.Select(l => l.ToEdit()).ToList());

    /// <summary>Saves the open order if it has unsaved changes. False means it could not be saved.</summary>
    private async Task<bool> SaveIfDirtyAsync()
    {
        if (EditId is null || IsReadOnly || !_dirty) return true;

        try
        {
            ApplyOrder(await _orders.SaveAsync(CompanyId, BuildEdit()));
            await RefreshAsync();
            return true;
        }
        catch (ChatOrderConflictException ex)
        {
            _dialogs.Warn(ex.Message, "Orders");
            if (await _orders.GetAsync(CompanyId, EditId.Value) is { } fresh) ApplyOrder(fresh);
            await RefreshAsync();
            return false;
        }
        catch (ChatOrderException ex)
        {
            _dialogs.Warn(ex.Message, "Orders");
            return false;
        }
    }

    [RelayCommand]
    private Task NewOrderAsync() => RunAsync(async () =>
    {
        // An empty untouched draft is reused rather than piling up blank orders.
        if (EditId is not null && EditStatus == ChatOrderStatus.Draft
            && string.IsNullOrWhiteSpace(EditText) && Lines.Count == 0)
        {
            StatusText = "This new order is empty — paste the message into it.";
            return;
        }

        if (!await SaveIfDirtyAsync()) return;

        var order = await _orders.CreateAsync(CompanyId, _session.User?.Id, "");
        Sort = ChatOrderSort.Newest;
        PageIndex = 0;
        ApplyOrder(order);
        await RefreshAsync();
        StatusText = $"Order {order.Number} created. Paste the customer's message and press Process.";
    });

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (EditId is null) return;
        if (await SaveIfDirtyAsync()) StatusText = $"Order {EditNumber} saved.";
    });

    [RelayCommand]
    private Task AddLineAsync() => RunAsync(() =>
    {
        if (EditId is null || IsReadOnly) return Task.CompletedTask;
        Lines.Add(new OrderLineViewModel(
            new ChatOrderLine { Quantity = 1m }, id => _catalogById.GetValueOrDefault(id), OnLineChanged));
        OnLineChanged();
        return Task.CompletedTask;
    });

    [RelayCommand]
    private void RemoveLine(OrderLineViewModel? line)
    {
        if (line is null || IsReadOnly) return;
        Lines.Remove(line);
        OnLineChanged();
    }

    [RelayCommand]
    private Task SaveLineAsProductAsync(OrderLineViewModel? line) => RunAsync(async () =>
    {
        if (line is null || IsReadOnly) return;
        var name = line.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _dialogs.Warn("Enter a product name first.", "Save as product");
            return;
        }
        if (line.Price <= 0m)
        {
            _dialogs.Warn($"Enter a price for '{name}' first.", "Save as product");
            return;
        }

        if (!_dialogs.Confirm(
                $"Add '{name}' as a new product in your catalogue at ₹{line.Price:N2}?\n\nNext time an order mentions this item, it will be recognized automatically.",
                "Save as product"))
            return;

        if (_products is null)
        {
            _dialogs.Warn("Product service is not available.", "Save as product");
            return;
        }

        var company = CompanyId;
        var similar = await _products.FindSimilarAsync(company, name);
        var same = similar.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        int productId;
        if (same is not null)
        {
            productId = same.Id;
        }
        else
        {
            var created = await _products.CreateAsync(company, new NewProduct
            {
                Name = name,
                RetailPrice = line.Price,
            });
            productId = created.Id;
        }

        _catalog = await _lookup.BrowseAsync(company, _session.WarehouseId, false, null, null, 2000);
        _catalogById = _catalog.ToDictionary(p => p.Id);
        CatalogChoices = new[] { NoProduct }.Concat(_catalog).ToList();
        OnPropertyChanged(nameof(CatalogChoices));

        line.ProductChoice = productId;
        line.UseMessageName = false;
        OnLineChanged();
        StatusText = $"Saved '{name}' (₹{line.Price:N2}) to your products catalogue.";
    });


    // ───────────────────────── AI processing ─────────────────────────

    private bool TryEndpoint(out AiEndpoint endpoint)
    {
        var url = _settings.Get(SettingKeys.AiEndpoint) is { Length: > 0 } e ? e : DefaultEndpoint;
        var key = _settings.Get(SettingKeys.AiApiKey) ?? "";
        var model = _settings.Get(SettingKeys.AiModel) ?? "";
        endpoint = new AiEndpoint(url, key, model);

        if (key.Length > 0 && model.Length > 0) return true;
        _dialogs.Warn("Open \"AI settings\" and enter your key and model name first.", "Orders");
        return false;
    }

    [RelayCommand]
    private Task ProcessAsync() => RunAsync(async () =>
    {
        if (EditId is null) return;
        if (!await SaveIfDirtyAsync()) return;
        if (!TryEndpoint(out var endpoint)) return;

        if (HasMultiShopInEdit)
        {
            var splits = MultiOrderSplitter.Split(EditText);
            if (splits.Count > 1)
            {
                var splitFirst = _dialogs.Confirm(
                    $"This message appears to contain {splits.Count} separate shops!\n\n" +
                    "Would you like to split it into separate orders before reading?\n\n" +
                    "Yes = Split into separate orders & read them\n" +
                    "No = Read as a single order",
                    "Multiple shops detected");

                if (splitFirst)
                {
                    await SplitCurrentOrderInternalAsync(promptConfirm: false);
                    await ProcessDraftsInternalAsync(promptConfirm: false);
                    return;
                }
            }
        }

        IsBusy = true;
        BusyText = $"Reading order {EditNumber}…";
        try
        {
            var result = await _orders.ProcessAsync(CompanyId, EditId.Value, endpoint, _catalog);
            ApplyOrder(result);
            StatusText = result.Status switch
            {
                ChatOrderStatus.Failed => result.StatusMessage ?? "Reading failed.",
                ChatOrderStatus.ReadyToConfirm => $"Order {result.Number} is read and ready to confirm.",
                _ => $"Order {result.Number}: {result.StatusMessage}",
            };
            await RefreshAsync();
        }
        finally
        {
            IsBusy = false;
        }
    });

    [RelayCommand]
    private Task SplitCurrentOrderAsync() => RunAsync(() => SplitCurrentOrderInternalAsync(promptConfirm: true));

    private async Task SplitCurrentOrderInternalAsync(bool promptConfirm)
    {
        if (EditId is null || IsReadOnly) return;
        var splits = MultiOrderSplitter.Split(EditText);
        if (splits.Count <= 1) return;

        if (promptConfirm && !_dialogs.Confirm(
                $"Split this message into {splits.Count} separate orders?\n\n" +
                $"• Order {EditNumber} will keep '{splits[0].CustomerName ?? "Shop 1"}'\n" +
                $"• {splits.Count - 1} new order drafts will be created for the other shops",
                "Split multi-shop message"))
            return;

        IsBusy = true;
        BusyText = $"Splitting into {splits.Count} orders…";
        try
        {
            var first = splits[0];
            EditText = first.Text;
            if (!string.IsNullOrWhiteSpace(first.CustomerName)) EditCustomerName = first.CustomerName;
            if (!string.IsNullOrWhiteSpace(first.CustomerPhone)) EditCustomerPhone = first.CustomerPhone;
            await SaveIfDirtyAsync();

            var remainingDrafts = splits.Skip(1)
                .Select(s => new NewChatOrderDraft(s.CustomerName, s.CustomerPhone, s.Text))
                .ToList();
            var created = await _orders.CreateBatchAsync(CompanyId, _session.User?.Id, remainingDrafts);

            await RefreshAsync();
            StatusText = $"Split into {splits.Count} orders (Order {EditNumber} updated, {created.Count} new orders created).";
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    /// <summary>
    /// Imports a single multi-shop message into separate order drafts.
    /// Returns the number of drafts created.
    /// </summary>
    public async Task<int> ImportMultiOrderBatchAsync(string text, bool autoProcessWithAi = false)
    {
        var splits = MultiOrderSplitter.Split(text);
        if (splits.Count == 0) return 0;

        var drafts = splits.Select(s => new NewChatOrderDraft(s.CustomerName, s.CustomerPhone, s.Text)).ToList();
        var created = await _orders.CreateBatchAsync(CompanyId, _session.User?.Id, drafts);

        PageIndex = 0;
        Sort = ChatOrderSort.Newest;
        FilterKey = "All";
        await RefreshAsync();

        if (created.Count > 0)
        {
            await OpenAsync(created[0].Id);
        }

        StatusText = $"Created {created.Count} order draft(s) from multi-shop text.";

        if (autoProcessWithAi)
        {
            await ProcessDraftsInternalAsync(promptConfirm: false);
        }

        return created.Count;
    }

    /// <summary>Reads every draft or failed order, one after another, so a slow AI is never flooded.</summary>
    [RelayCommand]
    private Task ProcessDraftsAsync() => RunAsync(() => ProcessDraftsInternalAsync(promptConfirm: true));

    private async Task ProcessDraftsInternalAsync(bool promptConfirm)
    {
        if (!await SaveIfDirtyAsync()) return;
        if (!TryEndpoint(out var endpoint)) return;

        var ids = new List<(long Id, int Number)>();
        foreach (var status in new[] { ChatOrderStatus.Draft, ChatOrderStatus.Failed })
        {
            for (var skip = 0; ; skip += 500)
            {
                var page = await _orders.ListAsync(CompanyId,
                    new ChatOrderQuery(Status: status, Sort: ChatOrderSort.Oldest, Skip: skip, Take: 500));
                ids.AddRange(page.Rows.Select(r => (r.Id, r.Number)));
                if (page.Rows.Count < 500) break;
            }
        }

        if (ids.Count == 0) { StatusText = "No draft or failed orders to read."; return; }
        if (promptConfirm && !_dialogs.Confirm($"Read {ids.Count} order(s) with the AI, one after another?", "Process drafts"))
            return;

        _batchCts = new CancellationTokenSource();
        IsBusy = true;
        int done = 0, failed = 0, skipped = 0;
        try
        {
            for (var i = 0; i < ids.Count && !_batchCts.IsCancellationRequested; i++)
            {
                BusyText = $"Reading order {ids[i].Number} ({i + 1} of {ids.Count})…";
                try
                {
                    var r = await _orders.ProcessAsync(CompanyId, ids[i].Id, endpoint, _catalog, _batchCts.Token);
                    if (r.Status == ChatOrderStatus.Failed)
                    {
                        // If it failed because of a rate limit, cool down 5s and retry this shop once
                        if (r.StatusMessage?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true
                            || r.StatusMessage?.Contains("429", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            BusyText = $"Rate limit reached. Cooling down 5s before retrying order {ids[i].Number}…";
                            await Task.Delay(5000, _batchCts.Token);
                            r = await _orders.ProcessAsync(CompanyId, ids[i].Id, endpoint, _catalog, _batchCts.Token);
                        }
                    }

                    if (r.Status == ChatOrderStatus.Failed) failed++; else done++;
                }
                catch (ChatOrderException) { skipped++; }       // e.g. an empty order

                // Pacing: Wait between shops so API rate limits are not violated
                if (i < ids.Count - 1 && !_batchCts.IsCancellationRequested)
                {
                    for (int countdown = 3; countdown > 0 && !_batchCts.IsCancellationRequested; countdown--)
                    {
                        BusyText = $"Order {ids[i].Number} done. Waiting {countdown}s before next shop ({i + 2} of {ids.Count})…";
                        await Task.Delay(1000, _batchCts.Token);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // User cancelled via Cancel button
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            _batchCts = null;
        }

        if (EditId is { } open && await _orders.GetAsync(CompanyId, open) is { } fresh) ApplyOrder(fresh);
        await RefreshAsync();
        StatusText = $"Read {done} order(s)"
                     + (failed > 0 ? $", {failed} failed (they stay as Failed — retry them)" : "")
                     + (skipped > 0 ? $", {skipped} had no text" : "") + ".";
    }

    [RelayCommand]
    private void CancelBatch() => _batchCts?.Cancel();

    // ───────────────────────── confirm / duplicate / delete ─────────────────────────

    [RelayCommand]
    private Task ConfirmAsync() => RunAsync(async () =>
    {
        if (EditId is null || IsReadOnly) return;
        if (!await SaveIfDirtyAsync()) return;
        if (!CanConfirm)
        {
            _dialogs.Warn($"Order {EditNumber} isn't ready to confirm.\n\n{EditMessage}", "Confirm order");
            return;
        }

        if (!_dialogs.Confirm(
                $"Confirm Order {EditNumber} for {(string.IsNullOrWhiteSpace(EditCustomerName) ? "a cash customer" : EditCustomerName)}?\n\n" +
                "This makes a REAL bill: it is paid in full in cash, counts in today's takings and takes a bill number.\n" +
                $"Items total: ₹{ItemsTotal:N2} (GST is added if your shop bills with GST).",
                "Confirm order"))
            return;

        var saveNew = false;
        var unlisted = Lines.Where(l => l.ProductChoice == 0).Select(l => l.Name.Trim()).ToList();
        if (unlisted.Count > 0)
        {
            saveNew = _dialogs.Confirm(
                "These items are not in your products:\n\n  •  " + string.Join("\n  •  ", unlisted) +
                "\n\nSave them as new products too, so next time they are found by themselves?\n\n" +
                "Yes = save as products and bill them\nNo = bill them on this order only",
                "Save as new products?");
        }

        IsBusy = true;
        BusyText = $"Making the bill for order {EditNumber}…";
        try
        {
            var options = new ConfirmOptions(
                _session.WarehouseId, _session.User?.Id, _settings.PrintLanguageCode, saveNew);
            var confirmed = await _orders.ConfirmAsync(CompanyId, EditId.Value, options);
            ApplyOrder(confirmed);
            await RefreshAsync();
            StatusText = $"Order {confirmed.Number} confirmed — bill {confirmed.InvoiceNumber}, paid in cash.";
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    });

    [RelayCommand]
    private Task DuplicateAsync() => RunAsync(async () =>
    {
        if (EditId is null) return;
        if (!await SaveIfDirtyAsync()) return;

        var copy = await _orders.DuplicateAsync(CompanyId, EditId.Value);
        PageIndex = 0;
        ApplyOrder(copy);
        await RefreshAsync();
        StatusText = $"Order {copy.Number} is a copy of the previous order.";
    });

    [RelayCommand]
    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (EditId is null) return;
        if (!_dialogs.Confirm($"Delete Order {EditNumber}? This cannot be undone.", "Delete order")) return;

        var id = EditId.Value;
        var number = EditNumber;
        await _orders.DeleteAsync(CompanyId, id);
        _checked.Remove(id);
        SelectedCount = _checked.Count;
        ClearEditor();
        await RefreshAsync();
        StatusText = $"Order {number} deleted.";
    });

    // ───────────────────────── selection ─────────────────────────

    [RelayCommand]
    private void SelectPage()
    {
        foreach (var r in Rows) r.IsChecked = true;
    }

    [RelayCommand]
    private Task SelectConfirmedAsync() => RunAsync(async () =>
    {
        // Every confirmed order, on every page, not just the ones currently showing.
        for (var skip = 0; ; skip += 500)
        {
            var page = await _orders.ListAsync(CompanyId,
                new ChatOrderQuery(Status: ChatOrderStatus.Confirmed, Skip: skip, Take: 500));
            foreach (var r in page.Rows) _checked.Add(r.Id);
            if (page.Rows.Count < 500) break;
        }

        SelectedCount = _checked.Count;
        await RefreshAsync();
        StatusText = $"{SelectedCount} order(s) selected.";
    });

    [RelayCommand]
    private void ClearSelection()
    {
        _checked.Clear();
        SelectedCount = 0;
        _loadingRows = true;
        try { foreach (var r in Rows) r.IsChecked = false; }
        finally { _loadingRows = false; }
    }

    // ───────────────────────── printing ─────────────────────────

    [RelayCommand]
    private Task PrintSelectedAsync() => PrintAsync(_checked.ToList(), pdfOnly: false);

    [RelayCommand]
    private Task SavePdfSelectedAsync() => PrintAsync(_checked.ToList(), pdfOnly: true);

    [RelayCommand]
    private Task PrintCurrentAsync() =>
        EditId is { } id && IsConfirmed ? PrintAsync(new List<long> { id }, pdfOnly: false) : Task.CompletedTask;

    /// <summary>
    /// Prints the bills of the given confirmed orders as one batch. Only confirmed orders have a
    /// bill; anything else is left out, and only after the shopkeeper has been told so. Printing
    /// changes nothing — no status, no new bill.
    /// </summary>
    private Task PrintAsync(IReadOnlyList<long> ids, bool pdfOnly) => RunAsync(async () =>
    {
        if (ids.Count == 0)
        {
            _dialogs.Warn("Tick the orders you want to print first.", "Print orders");
            return;
        }

        IsBusy = true;
        BusyText = $"Preparing {ids.Count} order(s)…";
        try
        {
            var idList = ids.Distinct().ToList();                 // one order can never print twice

            await using var db = await _dbFactory.CreateDbContextAsync();
            var rows = await db.ChatOrders.AsNoTracking()
                .Where(o => o.CompanyId == CompanyId && idList.Contains(o.Id))
                .Select(o => new { o.Id, o.Number, o.CustomerName, o.Status, o.SalesInvoiceId, o.CreatedAtUtc })
                .ToListAsync();

            var confirmed = rows
                .Where(r => r.Status == ChatOrderStatus.Confirmed && r.SalesInvoiceId is not null)
                .ToList();
            var left = idList.Count - confirmed.Count;

            if (confirmed.Count == 0)
            {
                _dialogs.Warn("None of the selected orders are confirmed yet. " +
                              "Only a confirmed order has a bill to print.", "Print orders");
                return;
            }

            if (left > 0 && !_dialogs.Confirm(
                    $"{left} of the {idList.Count} selected order(s) aren't confirmed, so they have no bill " +
                    $"and will be left out.\n\nPrint the {confirmed.Count} confirmed one(s)?", "Print orders"))
                return;

            var sorted = PrintSort switch
            {
                OrderPrintSort.Customer => confirmed
                    .OrderBy(r => r.CustomerName ?? "", StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(r => r.Number),
                OrderPrintSort.Time => confirmed.OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Number),
                _ => confirmed.OrderBy(r => r.Number),
            };

            var invoiceIds = sorted.Select(r => r.SalesInvoiceId!.Value).Distinct().ToList();
            var byId = (await db.SalesInvoices.Include(i => i.Lines).Include(i => i.Payments)
                    .Where(i => invoiceIds.Contains(i.Id)).ToListAsync())
                .ToDictionary(i => i.Id);
            var invoices = invoiceIds.Where(byId.ContainsKey).Select(i => byId[i]).ToList();

            var company = _session.Company ?? throw new InvalidOperationException("No company is open.");
            var printedOrderIds = confirmed.Select(c => c.Id).ToList();
            var billCountText = invoices.Count == 1 ? "1 bill" : $"{invoices.Count} bill(s)";

            if (pdfOnly || !await _print.PrintBatchAsync(company, invoices))
            {
                var path = await _print.SaveBatchPdfAsync(company, invoices);
                OpenFile(path);

                await RemovePrintedAsync(printedOrderIds);

                StatusText = pdfOnly
                    ? $"Saved {billCountText} as PDF and removed from orders: {path}"
                    : $"No roll printer is set, so {billCountText} saved as PDF and removed from orders: {path}";
                return;
            }

            await RemovePrintedAsync(printedOrderIds);

            // The dialog opening, or the job leaving the app, is as far as this can know.
            StatusText = _settings.Format == PaperFormat.A4
                ? $"Opened one PDF of {billCountText} and removed from orders — print it from the viewer."
                : $"Sent {billCountText} to the printer in one job and removed from orders.";
        }
        catch (Exception ex) when (ex is not ChatOrderException)
        {
            Log.Error(ex, "Batch print failed");
            _dialogs.Warn($"The print could not be prepared.\n\n{ex.Message}\n\n" +
                          "Your selection is kept — press Print again to retry.", "Print orders");
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    });

    private async Task RemovePrintedAsync(IReadOnlyList<long> printedOrderIds)
    {
        await _orders.DeletePrintedAsync(CompanyId, printedOrderIds);

        foreach (var printedId in printedOrderIds)
            _checked.Remove(printedId);
        SelectedCount = _checked.Count;

        if (EditId is long currentEditId && printedOrderIds.Contains(currentEditId))
            ClearEditor();

        await RefreshAsync();
    }


    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warning(ex, "Could not open {Path}", path); }
    }
}
