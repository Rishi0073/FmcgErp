using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using FmcgErp.Companion.Services;
using FmcgErp.Companion.ViewModels;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion.Views;

public partial class OrderChatPage : ContentPage
{
    private const string AiEndpointKey = "SavedAiEndpoint";
    private const string AiKeyKey = "SavedAiKey";
    private const string AiModelKey = "SavedAiModel";
    private const string SavedOrdersKey = "SavedChatOrdersJson";

    private readonly MobileAiOrderService _aiService = new();
    private readonly IBluetoothClient _client;
    private readonly Action<ImportBillPayload>? _importCallback;
    
    public ObservableCollection<OrderCardItemViewModel> AllOrders { get; } = new();
    public ObservableCollection<OrderCardItemViewModel> FilteredOrders { get; } = new();

    private string _currentFilter = "All";
    private int _orderCounter = 1;

    public OrderChatPage(IBluetoothClient client, Action<ImportBillPayload>? importCallback = null)
    {
        InitializeComponent();
        _client = client;
        _importCallback = importCallback;

        OrdersListView.ItemsSource = FilteredOrders;
        LoadAiSettings();
        LoadSavedOrders();
    }

    private void LoadAiSettings()
    {
        AiEndpointEntry.Text = Preferences.Default.Get(AiEndpointKey, "https://openrouter.ai/api/v1");
        AiKeyEntry.Text = Preferences.Default.Get(AiKeyKey, "");
        AiModelEntry.Text = Preferences.Default.Get(AiModelKey, "meta-llama/llama-3.2-3b-instruct:free");
    }

    private void OnToggleAiSettingsClicked(object sender, EventArgs e)
    {
        AiSettingsPanel.IsVisible = !AiSettingsPanel.IsVisible;
        ToggleAiSettingsBtn.Text = AiSettingsPanel.IsVisible ? "Collapse" : "Expand";
    }

    private async void OnSaveAiSettingsClicked(object sender, EventArgs e)
    {
        Preferences.Default.Set(AiEndpointKey, AiEndpointEntry.Text?.Trim() ?? "");
        Preferences.Default.Set(AiKeyKey, AiKeyEntry.Text?.Trim() ?? "");
        Preferences.Default.Set(AiModelKey, AiModelEntry.Text?.Trim() ?? "");
        await DisplayAlert("Saved", "AI settings saved successfully.", "OK");
        AiSettingsPanel.IsVisible = false;
        ToggleAiSettingsBtn.Text = "Expand";
    }

    private void OnFilterClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is string filter)
        {
            _currentFilter = filter;
            UpdateFilterPills();
            ApplyFilter();
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text?.Trim().ToLowerInvariant() ?? "";
        FilteredOrders.Clear();

        foreach (var order in AllOrders)
        {
            bool matchesFilter = _currentFilter switch
            {
                "Draft" => order.Status == MobileOrderStatus.Draft,
                "NeedsReview" => order.Status == MobileOrderStatus.NeedsReview,
                "ReadyToConfirm" => order.Status == MobileOrderStatus.ReadyToConfirm,
                "Confirmed" => order.Status == MobileOrderStatus.Confirmed,
                _ => true
            };

            if (!matchesFilter) continue;

            if (string.IsNullOrWhiteSpace(query))
            {
                FilteredOrders.Add(order);
            }
            else
            {
                bool matchesQuery = (order.CustomerName?.ToLowerInvariant().Contains(query) ?? false)
                    || (order.CustomerPhone?.Contains(query) ?? false)
                    || (order.RawText?.ToLowerInvariant().Contains(query) ?? false)
                    || (order.Number.ToString().Contains(query))
                    || order.Lines.Any(l => l.Name.ToLowerInvariant().Contains(query));

                if (matchesQuery)
                    FilteredOrders.Add(order);
            }
        }

        UpdateOrderStats();
    }

    private void UpdateFilterPills()
    {
        FilterAllBtn.BackgroundColor = _currentFilter == "All" ? Color.FromArgb("#1E293B") : Color.FromArgb("#E2E8F0");
        FilterAllBtn.TextColor = _currentFilter == "All" ? Colors.White : Color.FromArgb("#334155");

        FilterDraftBtn.BackgroundColor = _currentFilter == "Draft" ? Color.FromArgb("#1E293B") : Color.FromArgb("#E2E8F0");
        FilterDraftBtn.TextColor = _currentFilter == "Draft" ? Colors.White : Color.FromArgb("#334155");

        FilterReviewBtn.BackgroundColor = _currentFilter == "NeedsReview" ? Color.FromArgb("#1E293B") : Color.FromArgb("#E2E8F0");
        FilterReviewBtn.TextColor = _currentFilter == "NeedsReview" ? Colors.White : Color.FromArgb("#334155");

        FilterReadyBtn.BackgroundColor = _currentFilter == "ReadyToConfirm" ? Color.FromArgb("#1E293B") : Color.FromArgb("#E2E8F0");
        FilterReadyBtn.TextColor = _currentFilter == "ReadyToConfirm" ? Colors.White : Color.FromArgb("#334155");

        FilterConfirmedBtn.BackgroundColor = _currentFilter == "Confirmed" ? Color.FromArgb("#1E293B") : Color.FromArgb("#E2E8F0");
        FilterConfirmedBtn.TextColor = _currentFilter == "Confirmed" ? Colors.White : Color.FromArgb("#334155");
    }

    private void UpdateOrderStats()
    {
        int total = AllOrders.Count;
        int draft = AllOrders.Count(o => o.Status == MobileOrderStatus.Draft);
        int review = AllOrders.Count(o => o.Status == MobileOrderStatus.NeedsReview);
        int ready = AllOrders.Count(o => o.Status == MobileOrderStatus.ReadyToConfirm);
        int confirmed = AllOrders.Count(o => o.Status == MobileOrderStatus.Confirmed);

        OrderStatsLabel.Text = $"{total} orders · {draft} draft · {review} review · {ready} ready · {confirmed} confirmed";

        FilterAllBtn.Text = $"All ({total})";
        FilterDraftBtn.Text = $"Draft ({draft})";
        FilterReviewBtn.Text = $"Needs Review ({review})";
        FilterReadyBtn.Text = $"Ready ({ready})";
        FilterConfirmedBtn.Text = $"Confirmed ({confirmed})";
    }

    private async void OnPasteMultiOrderClicked(object sender, EventArgs e)
    {
        string sampleMulti = 
            "1. Laxmi General Store - 9820112233\n" +
            "MARIE 5/- : 10\n" +
            "Double Treat 5/- : 15\n" +
            "CakeSwisrol cho&van 10/- : 20\n\n" +
            "2. Balaji Kirana Mart - 9820445566\n" +
            "ElaichiToast 10/- : 25\n" +
            "Elaichi Toast 10/- 1 BOX : 2\n" +
            "Cho.Fld.Cook.150/- : 10\n\n" +
            "3. Abirami Biscuit Stall - 8450914267\n" +
            "Puff Straw. 5/- : 35\n" +
            "CakeDsireCh&Ch.5/- : 40\n" +
            "YumInst.Noodles5/- : 12";

        string chatText = await DisplayPromptAsync(
            "Paste Multi-Order",
            "Paste WhatsApp multi-order text (any format, multiple shops):",
            "Split & Import",
            "Cancel",
            initialValue: sampleMulti);

        if (string.IsNullOrWhiteSpace(chatText)) return;

        var extracted = MobileMultiOrderSplitter.Split(chatText);
        if (extracted.Count == 0) return;

        var catalog = await SobiscoCatalogStore.GetCatalogAsync();

        foreach (var ex in extracted)
        {
            var order = new OrderCardItemViewModel
            {
                Number = _orderCounter++,
                CustomerName = string.IsNullOrWhiteSpace(ex.CustomerName) ? $"Shop {_orderCounter - 1}" : ex.CustomerName,
                CustomerPhone = ex.CustomerPhone ?? "",
                RawText = ex.Text,
                Status = MobileOrderStatus.Draft
            };

            // Pre-parse using fast local regex match against catalog
            ParseOrderLinesLocally(order, ex.Text, catalog);
            AllOrders.Insert(0, order);
        }

        SaveOrdersToStorage();
        ApplyFilter();

        bool runAi = await DisplayAlert(
            "Multi-Order Imported",
            $"Created {extracted.Count} order cards.\n\nRun AI on all drafts right now?",
            "Yes (Run AI)", "Later");

        if (runAi)
        {
            await ProcessAllDraftsAsync();
        }
    }

    private void ParseOrderLinesLocally(OrderCardItemViewModel order, string text, IReadOnlyList<MobileProductItem> catalog)
    {
        order.Lines.Clear();
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#") || trimmed.StartsWith("*") && trimmed.EndsWith("*"))
                continue;

            // Match Qty e.g. "Item : 10", "Item - 10", "Item 10 pkt"
            decimal qty = 1;
            string itemName = trimmed;

            var match = Regex.Match(trimmed, @"^(.*?)(?:[:=\-]\s*|\s+)(\d+(?:\.\d+)?)\s*(?:pkt|pcs|box|case|ctn|kg|gm|g)?$", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                itemName = match.Groups[1].Value.Trim();
                if (decimal.TryParse(match.Groups[2].Value, out var q)) qty = q;
            }

            var clean = Regex.Replace(itemName, @"^[\d\.\)\:\-\s]+", "").Trim();
            if (clean.Length < 2) continue;

            // Find best matching Sobisco product
            var matchedProduct = catalog.FirstOrDefault(p =>
                string.Equals(p.Code, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Barcode, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, clean, StringComparison.OrdinalIgnoreCase) ||
                p.Name.StartsWith(clean, StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith(p.Name, StringComparison.OrdinalIgnoreCase));

            if (matchedProduct == null)
            {
                var lower = clean.ToLowerInvariant();
                matchedProduct = catalog.FirstOrDefault(p => p.Name.ToLowerInvariant().Contains(lower) || lower.Contains(p.Name.ToLowerInvariant()));
            }

            if (matchedProduct != null)
            {
                order.Lines.Add(new OrderCardLineViewModel
                {
                    Name = matchedProduct.Name,
                    SourceText = rawLine,
                    Quantity = qty,
                    Price = matchedProduct.WholesalePrice,
                    Barcode = matchedProduct.Barcode,
                    LowConfidence = false
                });
            }
            else
            {
                order.Lines.Add(new OrderCardLineViewModel
                {
                    Name = clean,
                    SourceText = rawLine,
                    Quantity = qty,
                    Price = 50.00m,
                    LowConfidence = true
                });
            }
        }

        order.Status = order.Lines.Any(l => l.LowConfidence) ? MobileOrderStatus.NeedsReview : MobileOrderStatus.ReadyToConfirm;
        order.NotifyTotalsChanged();
    }

    private async void OnNewSingleOrderClicked(object sender, EventArgs e)
    {
        string name = await DisplayPromptAsync("New Order", "Enter Customer / Kirana Shop Name:", "Create", "Cancel", "Retail Customer");
        if (string.IsNullOrWhiteSpace(name)) return;

        var order = new OrderCardItemViewModel
        {
            Number = _orderCounter++,
            CustomerName = name.Trim(),
            Status = MobileOrderStatus.Draft
        };

        AllOrders.Insert(0, order);
        SaveOrdersToStorage();
        ApplyFilter();

        await Navigation.PushAsync(new OrderReviewPage(order, _client, OnOrderUpdated, _importCallback));
    }

    private async void OnReviewOrderClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardItemViewModel order)
        {
            await Navigation.PushAsync(new OrderReviewPage(order, _client, OnOrderUpdated, _importCallback));
        }
    }

    private void OnOrderUpdated(OrderCardItemViewModel order)
    {
        SaveOrdersToStorage();
        ApplyFilter();
    }

    private async void OnProcessAllDraftsClicked(object sender, EventArgs e)
    {
        await ProcessAllDraftsAsync();
    }

    private async Task ProcessAllDraftsAsync()
    {
        var drafts = AllOrders.Where(o => o.Status == MobileOrderStatus.Draft || o.Status == MobileOrderStatus.Failed || o.Status == MobileOrderStatus.NeedsReview).ToList();
        if (drafts.Count == 0)
        {
            await DisplayAlert("Orders", "No draft orders to process with AI.", "OK");
            return;
        }

        string endpoint = Preferences.Default.Get(AiEndpointKey, "https://openrouter.ai/api/v1");
        string key = Preferences.Default.Get(AiKeyKey, "");
        string model = Preferences.Default.Get(AiModelKey, "meta-llama/llama-3.2-3b-instruct:free");

        if (string.IsNullOrWhiteSpace(key))
        {
            await DisplayAlert("AI Settings Required", "Please tap 'Expand' above and enter your AI API key.", "OK");
            AiSettingsPanel.IsVisible = true;
            ToggleAiSettingsBtn.Text = "Collapse";
            return;
        }

        var aiEndpoint = new MobileAiEndpoint(endpoint, key, model);
        var catalog = await SobiscoCatalogStore.GetCatalogAsync();

        int processed = 0;
        foreach (var order in drafts)
        {
            try
            {
                order.StatusMessage = "AI analyzing...";
                var analysis = await _aiService.AnalyseAsync(aiEndpoint, order.RawText, catalog);
                
                if (!string.IsNullOrWhiteSpace(analysis.CustomerName))
                    order.CustomerName = analysis.CustomerName;
                if (!string.IsNullOrWhiteSpace(analysis.CustomerPhone))
                    order.CustomerPhone = analysis.CustomerPhone;

                order.Lines.Clear();
                foreach (var line in analysis.Lines)
                {
                    var matched = line.ProductId.HasValue ? catalog.FirstOrDefault(p => p.Id == line.ProductId.Value) : null;
                    order.Lines.Add(new OrderCardLineViewModel
                    {
                        Name = matched?.Name ?? line.Name ?? line.Text,
                        SourceText = line.Text,
                        Quantity = line.Quantity,
                        Price = matched?.WholesalePrice ?? 50.00m,
                        Barcode = matched?.Barcode ?? "",
                        LowConfidence = line.Confidence < 0.8 || matched == null
                    });
                }

                order.Status = order.Lines.Any(l => l.LowConfidence) ? MobileOrderStatus.NeedsReview : MobileOrderStatus.ReadyToConfirm;
                order.StatusMessage = "AI processing complete";
                order.NotifyTotalsChanged();
                processed++;
            }
            catch (Exception ex)
            {
                order.Status = MobileOrderStatus.Failed;
                order.StatusMessage = ex.Message;
            }
        }

        SaveOrdersToStorage();
        ApplyFilter();
        await DisplayAlert("AI Processing Done", $"Processed {processed} order(s) successfully.", "OK");
    }

    private async void OnSendOrderToPcClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardItemViewModel order)
        {
            await SendOrderToPcInternal(order, autoPrint: false);
        }
    }

    private async void OnPrintOrderClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardItemViewModel order)
        {
            await SendOrderToPcInternal(order, autoPrint: true);
        }
    }

    private async Task SendOrderToPcInternal(OrderCardItemViewModel order, bool autoPrint)
    {
        if (order.Lines.Count == 0)
        {
            await DisplayAlert("Empty Order", "This order has no items to bill.", "OK");
            return;
        }

        var payload = new ImportBillPayload
        {
            CustomerName = order.CustomerName,
            CustomerPhone = order.CustomerPhone,
            TotalAmount = order.TotalAmount,
            CashAmount = order.TotalAmount,
            AutoPrint = autoPrint,
            Notes = $"From Mobile Order Chat #{order.Number}",
            Items = order.Lines.Select(l => new ImportBillItemDto
            {
                Name = l.Name,
                Quantity = l.Quantity,
                Price = l.Price,
                Barcode = l.Barcode
            }).ToList()
        };

        if (_client == null || !_client.IsConnected)
        {
            bool fallback = await DisplayAlert(
                "PC Not Connected",
                "Phone is not connected to PC POS. Would you like to load this bill into the mobile counter instead?",
                "Load in Phone Bill", "Cancel");

            if (fallback && _importCallback != null)
            {
                _importCallback(payload);
                await Navigation.PopToRootAsync();
            }
            return;
        }

        payload.AutoPrint = autoPrint;
        await _client.SendMessageAsync(MessageTypes.ImportBill, payload);
        order.Status = MobileOrderStatus.Confirmed;
        order.NotifyTotalsChanged();
        SaveOrdersToStorage();
        ApplyFilter();

        string actionText = autoPrint ? "imported and printed on PC" : "imported into PC POS";
        await DisplayAlert("Success", $"Order #{order.Number} ({order.CustomerName}) successfully {actionText}!", "OK");
    }

    private void OnSelectAllOrdersClicked(object sender, EventArgs e)
    {
        bool target = FilteredOrders.Any(o => !o.IsChecked);
        foreach (var o in FilteredOrders)
            o.IsChecked = target;
    }

    private async void OnSendSelectedToPcClicked(object sender, EventArgs e)
    {
        var selected = FilteredOrders.Where(o => o.IsChecked).ToList();
        if (selected.Count == 0)
        {
            await DisplayAlert("None Selected", "Select at least one order using the checkboxes.", "OK");
            return;
        }

        foreach (var o in selected)
        {
            await SendOrderToPcInternal(o, autoPrint: false);
        }
    }

    private async void OnPrintSelectedOnPcClicked(object sender, EventArgs e)
    {
        var selected = FilteredOrders.Where(o => o.IsChecked).ToList();
        if (selected.Count == 0)
        {
            await DisplayAlert("None Selected", "Select at least one order using the checkboxes.", "OK");
            return;
        }

        foreach (var o in selected)
        {
            await SendOrderToPcInternal(o, autoPrint: true);
        }
    }

    private void SaveOrdersToStorage()
    {
        try
        {
            var dtos = AllOrders.Select(o => new
            {
                o.Id,
                o.Number,
                o.CustomerName,
                o.CustomerPhone,
                o.RawText,
                Status = (int)o.Status,
                o.StatusMessage,
                Lines = o.Lines.Select(l => new
                {
                    l.Name,
                    l.SourceText,
                    l.Quantity,
                    l.Price,
                    l.Barcode,
                    l.LowConfidence
                }).ToList()
            }).ToList();

            string json = JsonSerializer.Serialize(dtos);
            Preferences.Default.Set(SavedOrdersKey, json);
        }
        catch { }
    }

    private void LoadSavedOrders()
    {
        try
        {
            string json = Preferences.Default.Get(SavedOrdersKey, "");
            if (string.IsNullOrWhiteSpace(json))
            {
                LoadDefaultDemoOrders();
                return;
            }

            using var doc = JsonDocument.Parse(json);
            AllOrders.Clear();
            int maxNum = 1;

            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                var o = new OrderCardItemViewModel
                {
                    Id = elem.TryGetProperty("Id", out var idElem) ? idElem.GetInt64() : DateTime.UtcNow.Ticks,
                    Number = elem.TryGetProperty("Number", out var numElem) ? numElem.GetInt32() : maxNum,
                    CustomerName = elem.TryGetProperty("CustomerName", out var cn) ? cn.GetString() ?? "" : "",
                    CustomerPhone = elem.TryGetProperty("CustomerPhone", out var cp) ? cp.GetString() ?? "" : "",
                    RawText = elem.TryGetProperty("RawText", out var rt) ? rt.GetString() ?? "" : "",
                    Status = elem.TryGetProperty("Status", out var st) ? (MobileOrderStatus)st.GetInt32() : MobileOrderStatus.Draft,
                    StatusMessage = elem.TryGetProperty("StatusMessage", out var sm) ? sm.GetString() ?? "" : ""
                };

                if (o.Number >= maxNum) maxNum = o.Number + 1;

                if (elem.TryGetProperty("Lines", out var linesElem) && linesElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var le in linesElem.EnumerateArray())
                    {
                        o.Lines.Add(new OrderCardLineViewModel
                        {
                            Name = le.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "",
                            SourceText = le.TryGetProperty("SourceText", out var stx) ? stx.GetString() ?? "" : "",
                            Quantity = le.TryGetProperty("Quantity", out var q) ? q.GetDecimal() : 1m,
                            Price = le.TryGetProperty("Price", out var p) ? p.GetDecimal() : 0m,
                            Barcode = le.TryGetProperty("Barcode", out var b) ? b.GetString() ?? "" : "",
                            LowConfidence = le.TryGetProperty("LowConfidence", out var lc) && lc.GetBoolean()
                        });
                    }
                }

                o.NotifyTotalsChanged();
                AllOrders.Add(o);
            }

            _orderCounter = maxNum;
            ApplyFilter();
        }
        catch
        {
            LoadDefaultDemoOrders();
        }
    }

    private void LoadDefaultDemoOrders()
    {
        AllOrders.Clear();
        var o1 = new OrderCardItemViewModel
        {
            Number = 1,
            CustomerName = "Abirami Biscuit Stall",
            CustomerPhone = "8450914267",
            RawText = "MARIE 5/- : 10\nDouble Treat 5/- : 15\nCho.Fld.Cook.150/- : 20\nCakeSwisrol cho&van 10/- : 25\nElaichiToast 10/- : 25\nElaichi Toast 10/- 1 BOX : 2",
            Status = MobileOrderStatus.ReadyToConfirm
        };
        o1.Lines.Add(new OrderCardLineViewModel { Name = "MARIE 5/-", Quantity = 10, Price = 51.00m, Barcode = "SB039" });
        o1.Lines.Add(new OrderCardLineViewModel { Name = "Double Treat 5/-", Quantity = 15, Price = 51.00m, Barcode = "SB013" });
        o1.Lines.Add(new OrderCardLineViewModel { Name = "Cho.Fld.Cook.150/-", Quantity = 20, Price = 130.00m, Barcode = "SB075" });
        o1.Lines.Add(new OrderCardLineViewModel { Name = "CakeSwisrol cho&van 10/-", Quantity = 25, Price = 102.00m, Barcode = "SB103" });
        o1.Lines.Add(new OrderCardLineViewModel { Name = "ElaichiToast 10/-", Quantity = 25, Price = 8.50m, Barcode = "SB201" });
        o1.Lines.Add(new OrderCardLineViewModel { Name = "Elaichi Toast 10/- 1 BOX", Quantity = 2, Price = 340.00m, Barcode = "4" });
        o1.NotifyTotalsChanged();

        var o2 = new OrderCardItemViewModel
        {
            Number = 2,
            CustomerName = "Balaji Kirana Dharavi",
            CustomerPhone = "9820445566",
            RawText = "Puff Straw. 5/- : 30\nCakeDsireCh&Ch.5/- : 40\nYumInst.Noodles5/- : 12\nBourbon Biscuit 10/-RS : 5",
            Status = MobileOrderStatus.NeedsReview
        };
        o2.Lines.Add(new OrderCardLineViewModel { Name = "Puff Straw. 5/-", Quantity = 30, Price = 51.00m, Barcode = "SB026" });
        o2.Lines.Add(new OrderCardLineViewModel { Name = "CakeDsireCh&Ch.5/-", Quantity = 40, Price = 51.00m, Barcode = "SB106" });
        o2.Lines.Add(new OrderCardLineViewModel { Name = "YumInst.Noodles5/-", Quantity = 12, Price = 48.00m, Barcode = "SB301" });
        o2.Lines.Add(new OrderCardLineViewModel { Name = "Bourbon Biscuit 10/-RS", Quantity = 5, Price = 555.02m, Barcode = "SB083", LowConfidence = true });
        o2.NotifyTotalsChanged();

        AllOrders.Add(o1);
        AllOrders.Add(o2);
        _orderCounter = 3;
        ApplyFilter();
    }
}
