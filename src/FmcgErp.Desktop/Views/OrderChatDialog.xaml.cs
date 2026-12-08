using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Ledger;
using FmcgErp.Domain;
using FmcgErp.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Paste a customer's WhatsApp order, let the AI read it, then confirm each line before it goes
/// on the bill. The AI only proposes — nothing reaches the bill until the shopkeeper ticks it.
/// </summary>
public partial class OrderChatDialog : Window
{
    private const string DefaultEndpoint = "https://kiraai.vn/api/v1";

    private readonly IOrderChatService _ai = App.Services.GetRequiredService<IOrderChatService>();
    private readonly IAppSettings _settings = App.Services.GetRequiredService<IAppSettings>();
    private readonly ISessionService _session = App.Services.GetRequiredService<ISessionService>();
    private readonly IProductLookupService _lookup = App.Services.GetRequiredService<IProductLookupService>();
    private readonly ICustomerLedgerService _ledger = App.Services.GetRequiredService<ICustomerLedgerService>();
    private readonly IProductService _products = App.Services.GetRequiredService<IProductService>();

    private IReadOnlyList<ProductLookup> _catalog = Array.Empty<ProductLookup>();
    private readonly ObservableCollection<OrderRow> _rows = new();

    /// <summary>The customer to put on the bill — found or newly added — or null for a cash customer.</summary>
    public int? CustomerId { get; private set; }

    /// <summary>The lines the shopkeeper confirmed, ready to add to the bill.</summary>
    public IReadOnlyList<(ProductLookup Product, decimal Quantity)> Confirmed { get; private set; }
        = Array.Empty<(ProductLookup, decimal)>();

    /// <summary>Items not in the catalogue, to go on this bill only, under the name the customer wrote.</summary>
    public IReadOnlyList<(string Name, decimal Price, decimal Quantity)> QuickItems { get; private set; }
        = Array.Empty<(string, decimal, decimal)>();

    private sealed record NamedItem(string Name, decimal Price, decimal Quantity);

    public OrderChatDialog()
    {
        InitializeComponent();
        ResultList.ItemsSource = _rows;

        EndpointBox.Text = _settings.Get(SettingKeys.AiEndpoint) is { Length: > 0 } e ? e : DefaultEndpoint;
        KeyBox.Password = _settings.Get(SettingKeys.AiApiKey) ?? "";
        ModelBox.Text = _settings.Get(SettingKeys.AiModel) ?? "";
        SettingsExpander.IsExpanded = KeyBox.Password.Length == 0 || ModelBox.Text.Length == 0;

        Loaded += async (_, _) =>
        {
            _catalog = await _lookup.BrowseAsync(
                _session.CompanyId, _session.WarehouseId, false, null, null, 400);
            MessageBox.Focus();
        };
    }

    private async Task SaveSettingsAsync()
    {
        await _settings.SetAsync(SettingKeys.AiEndpoint, EndpointBox.Text.Trim());
        await _settings.SetAsync(SettingKeys.AiApiKey, KeyBox.Password.Trim());
        await _settings.SetAsync(SettingKeys.AiModel, ModelBox.Text.Trim());
    }

    private async void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        await SaveSettingsAsync();
        StatusText.Text = "AI settings saved.";
    }

    private async void OnAnalyseClick(object sender, RoutedEventArgs e)
    {
        var message = MessageBox.Text.Trim();
        if (message.Length == 0)
        {
            StatusText.Text = "Paste the customer's message first.";
            return;
        }

        await SaveSettingsAsync();
        AnalyseButton.IsEnabled = false;
        ConfirmButton.IsEnabled = false;
        StatusText.Text = "Reading the message…";
        _rows.Clear();

        try
        {
            var analysis = await _ai.AnalyseAsync(
                new AiEndpoint(EndpointBox.Text, KeyBox.Password, ModelBox.Text), message, _catalog);

            foreach (var d in analysis.Lines) _rows.Add(OrderRow.From(d, _catalog));

            // Only fill what the message actually said; never wipe something the shopkeeper typed.
            if (analysis.CustomerName is not null) CustomerNameBox.Text = analysis.CustomerName;
            if (analysis.CustomerPhone is not null) CustomerPhoneBox.Text = analysis.CustomerPhone;
            await ShowCustomerNoteAsync();

            var check = _rows.Count(r => r.NeedsAttention);
            StatusText.Text = _rows.Count == 0
                ? "The AI found no items in that message."
                : check == 0
                    ? $"{_rows.Count} item(s) found. Please check them, then add to the bill."
                    : $"{_rows.Count} item(s) found — {check} in red need your eye. Pick the right product for them.";
            ConfirmButton.IsEnabled = _rows.Count > 0;
        }
        catch (AiException ex)
        {
            StatusText.Text = ex.Message;
            if (ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("model", StringComparison.OrdinalIgnoreCase))
                SettingsExpander.IsExpanded = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Order chat analysis failed");
            StatusText.Text = "Something went wrong reading that message. Try again.";
        }
        finally
        {
            AnalyseButton.IsEnabled = true;
        }
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var chosen = new List<(ProductLookup, decimal)>();
        var named = new List<NamedItem>();

        foreach (var row in _rows.Where(r => r.Include))
        {
            if (!decimal.TryParse(row.QuantityText, NumberStyles.Number, CultureInfo.InvariantCulture, out var qty)
                || qty <= 0m)
            {
                StatusText.Text = $"Enter a quantity for \"{row.Text}\".";
                return;
            }

            if (row.UseMessageName)
            {
                var name = row.ItemName.Trim();
                if (name.Length == 0)
                {
                    StatusText.Text = $"Give \"{row.Text}\" a name or untick it.";
                    return;
                }
                if (!decimal.TryParse(row.PriceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var price)
                    || price <= 0m)
                {
                    StatusText.Text = $"Enter a price for \"{name}\" — it is not in your products.";
                    return;
                }
                named.Add(new NamedItem(name, price, qty));
            }
            else
            {
                if (row.Selected is null)
                {
                    StatusText.Text = $"Pick a product for \"{row.Text}\" or untick it.";
                    return;
                }
                chosen.Add((row.Selected, qty));
            }
        }

        if (chosen.Count + named.Count == 0)
        {
            StatusText.Text = "Tick at least one item to add.";
            return;
        }

        // Saving a product is a lasting change to the catalogue, so it is always asked, never assumed.
        var saveAsProducts = false;
        if (named.Count > 0)
        {
            var list = string.Join("\n", named.Select(n => $"  •  {n.Name}  —  ₹{n.Price:0.##}"));
            var answer = System.Windows.MessageBox.Show(this,
                $"These items are not in your products:\n\n{list}\n\n" +
                "Save them as new products too, so next time they are found by themselves?\n\n" +
                "Yes  =  save as products and add to the bill\n" +
                "No  =  add to this bill only\n" +
                "Cancel  =  go back",
                "Save as new products?", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            saveAsProducts = answer == MessageBoxResult.Yes;
        }

        ConfirmButton.IsEnabled = false;
        try
        {
            CustomerId = await ResolveCustomerAsync();

            var billOnly = new List<(string, decimal, decimal)>();
            foreach (var item in named)
            {
                if (saveAsProducts) chosen.Add((await SaveAsProductAsync(item), item.Quantity));
                else billOnly.Add((item.Name, item.Price, item.Quantity));
            }
            QuickItems = billOnly;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Order chat could not finish saving");
            StatusText.Text = "Could not save everything. Nothing was added to the bill — try again.";
            ConfirmButton.IsEnabled = true;
            return;
        }

        Confirmed = chosen;
        DialogResult = true;
    }

    /// <summary>Makes the item a real product — or reuses the one already saved under that exact name.</summary>
    private async Task<ProductLookup> SaveAsProductAsync(NamedItem item)
    {
        var company = _session.CompanyId;
        var same = (await _products.FindSimilarAsync(company, item.Name))
            .FirstOrDefault(p => string.Equals(p.Name, item.Name, StringComparison.OrdinalIgnoreCase));

        var id = same?.Id
                 ?? (await _products.CreateAsync(company, new NewProduct { Name = item.Name, RetailPrice = item.Price })).Id;

        return await _lookup.GetByIdAsync(company, _session.WarehouseId, id)
               ?? throw new InvalidOperationException($"Could not load the product '{item.Name}'.");
    }

    /// <summary>The per-row button: use the product the AI picked, or the name exactly as the customer wrote it.</summary>
    private void OnToggleNameClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OrderRow row }) row.UseMessageName = !row.UseMessageName;
    }

    private string? PhoneOrNull() => CustomerPhoneBox.Text.Trim() is { Length: > 0 } p ? p : null;

    /// <summary>An existing customer with this phone, else this name, else a close name.</summary>
    private async Task<LedgerParty?> FindExistingAsync(string name, string? phone)
    {
        if (name.Length == 0 && phone is null) return null;
        var similar = await _ledger.FindSimilarAsync(_session.CompanyId, name, phone);
        return (phone is null ? null : similar.FirstOrDefault(c => c.Mobile == phone))
            ?? similar.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (name.Length >= 3 ? similar.FirstOrDefault() : null);
    }

    private async Task ShowCustomerNoteAsync()
    {
        var name = CustomerNameBox.Text.Trim();
        var phone = PhoneOrNull();
        if (name.Length == 0 && phone is null) { CustomerNote.Text = ""; return; }

        var match = await FindExistingAsync(name, phone);
        CustomerNote.Text = match is not null
            ? $"Existing customer: {match.Name}. Change the name if this is a different shop."
            : name.Length > 0
                ? "New customer — will be added when you confirm."
                : "That number is not saved to any customer, so the bill stays a cash customer.";
    }

    private async void OnCustomerEdited(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        await ShowCustomerNoteAsync();
    }

    /// <summary>
    /// Finds the customer the message is from, or adds them as a new one. A phone number is added
    /// to an existing customer only when they have none — a saved number is never overwritten.
    /// </summary>
    private async Task<int?> ResolveCustomerAsync()
    {
        var name = CustomerNameBox.Text.Trim();
        var phone = PhoneOrNull();

        var match = await FindExistingAsync(name, phone);
        if (match is not null)
        {
            if (phone is not null && string.IsNullOrWhiteSpace(match.Mobile)
                && await _ledger.GetPartyAsync(_session.CompanyId, match.Id) is { } party)
            {
                await _ledger.UpdateAsync(_session.CompanyId, party.Id, new CustomerDetails
                {
                    Name = party.Name, Mobile = phone, Address = party.Address, City = party.City,
                    Type = party.Type, PriceTier = party.PriceTier, CreditLimit = party.CreditLimit,
                    OpeningBalance = party.OpeningBalance, RouteName = party.RouteName,
                });
            }
            return match.Id;
        }

        if (name.Length == 0) return null;          // a phone number alone cannot make a customer

        var created = await _ledger.CreateAsync(
            _session.CompanyId, new CustomerDetails { Name = name, Mobile = phone });
        return created.Id;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>One line of the proposed order, editable before it is confirmed.</summary>
public sealed class OrderRow : ObservableObject
{
    private bool _include;
    private string _quantityText = "1";
    private ProductLookup? _selected;
    private bool _userPicked;
    private bool _lowConfidence;
    private bool _useMessageName;
    private string _itemName = "";
    private string _priceText = "";

    public string Text { get; init; } = "";
    public IReadOnlyList<ProductLookup> Options { get; init; } = Array.Empty<ProductLookup>();

    public bool Include { get => _include; set => SetProperty(ref _include, value); }
    public string QuantityText { get => _quantityText; set => SetProperty(ref _quantityText, value); }

    public ProductLookup? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            _userPicked = true;                        // a hand-picked product no longer needs a warning
            if (value is not null) Include = true;
            OnPropertyChanged(nameof(NeedsAttention));
            OnPropertyChanged(nameof(Note));
        }
    }

    /// <summary>True when the item goes on the bill under the customer's own name, not a catalogue product.</summary>
    public bool UseMessageName
    {
        get => _useMessageName;
        set
        {
            if (!SetProperty(ref _useMessageName, value)) return;
            if (value) Include = true;
            RefreshState();
            OnPropertyChanged(nameof(ToggleLabel));
        }
    }

    public string ItemName { get => _itemName; set { if (SetProperty(ref _itemName, value)) RefreshState(); } }
    public string PriceText { get => _priceText; set { if (SetProperty(ref _priceText, value)) RefreshState(); } }

    public string ToggleLabel => _useMessageName ? "Use a product" : "Use message name";

    private bool HasPrice => decimal.TryParse(_priceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) && p > 0m;

    private void RefreshState()
    {
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(Note));
    }

    public bool NeedsAttention => _useMessageName
        ? !HasPrice || _itemName.Trim().Length == 0
        : _selected is null || (_lowConfidence && !_userPicked);

    public string Note => _useMessageName
        ? (HasPrice ? $"Not in your products — goes on the bill as \"{_itemName.Trim()}\""
                    : "Not in your products — enter a price")
        : _selected is null ? "No match found — pick the product, or use the message name"
        : NeedsAttention ? "Not sure — please check this one" : "Matched";

    /// <summary>The AI's pick first, then its alternatives, then the rest of the catalogue to choose from.</summary>
    public static OrderRow From(OrderLineDraft d, IReadOnlyList<ProductLookup> catalog)
    {
        var byId = catalog.ToDictionary(p => p.Id);
        var ordered = new List<ProductLookup>();
        if (d.ProductId is int pid && byId.TryGetValue(pid, out var top)) ordered.Add(top);
        foreach (var a in d.Alternatives) if (byId.TryGetValue(a, out var alt)) ordered.Add(alt);
        ordered.AddRange(catalog.Where(p => !ordered.Contains(p)).OrderBy(p => p.Name));

        var row = new OrderRow
        {
            Text = d.Text,
            _itemName = Capitalise(d.Name ?? d.Text),
            _useMessageName = d.ProductId is null || !byId.ContainsKey(d.ProductId.Value),
            Options = ordered,
            _lowConfidence = d.Confidence < 0.75,
            _quantityText = d.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
            _selected = d.ProductId is int p && byId.ContainsKey(p) ? byId[p] : null,
        };
        row._include = true;      // an unmatched item is ready to add by name once it has a price
        return row;
    }

    private static string Capitalise(string s) =>
        s.Trim() is { Length: > 0 } t ? char.ToUpperInvariant(t[0]) + t[1..] : "";
}
