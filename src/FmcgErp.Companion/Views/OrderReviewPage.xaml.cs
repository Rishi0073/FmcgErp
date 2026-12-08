using System.Text.Json;
using FmcgErp.Companion.Services;
using FmcgErp.Companion.ViewModels;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion.Views;

public partial class OrderReviewPage : ContentPage
{
    private readonly OrderCardItemViewModel _order;
    private readonly IBluetoothClient _client;
    private readonly Action<OrderCardItemViewModel> _onUpdated;
    private readonly Action<ImportBillPayload>? _importCallback;
    private readonly MobileAiOrderService _aiService = new();

    public OrderReviewPage(
        OrderCardItemViewModel order,
        IBluetoothClient client,
        Action<OrderCardItemViewModel> onUpdated,
        Action<ImportBillPayload>? importCallback = null)
    {
        InitializeComponent();
        _order = order;
        _client = client;
        _onUpdated = onUpdated;
        _importCallback = importCallback;

        CustomerNameEntry.Text = _order.CustomerName;
        CustomerPhoneEntry.Text = _order.CustomerPhone;
        RawTextEditor.Text = _order.RawText;
        UpdateStatusLabel();

        LinesListView.ItemsSource = _order.Lines;
        UpdateTotals();
    }

    private void UpdateStatusLabel()
    {
        OrderStatusLabel.Text = $"Status: {_order.StatusText}";
        OrderStatusLabel.TextColor = _order.StatusColor;
    }

    private void UpdateTotals()
    {
        OrderLineCountLabel.Text = $"{_order.Lines.Count} items";
        OrderTotalLabel.Text = $"Total: ₹{_order.TotalAmount:0.##}";
        _order.NotifyTotalsChanged();
    }

    private async void OnReRunAiClicked(object sender, EventArgs e)
    {
        string raw = RawTextEditor.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            await DisplayAlert("Empty Text", "Enter or paste order text in the box below to run AI.", "OK");
            return;
        }

        string endpoint = Preferences.Default.Get("SavedAiEndpoint", "https://openrouter.ai/api/v1");
        string key = Preferences.Default.Get("SavedAiKey", "");
        string model = Preferences.Default.Get("SavedAiModel", "meta-llama/llama-3.2-3b-instruct:free");

        if (string.IsNullOrWhiteSpace(key))
        {
            await DisplayAlert("AI Settings Required", "Please configure AI API Key in the Orders Workspace AI settings first.", "OK");
            return;
        }

        var aiEndpoint = new MobileAiEndpoint(endpoint, key, model);
        var catalog = await SobiscoCatalogStore.GetCatalogAsync();

        try
        {
            OrderStatusLabel.Text = "Status: AI analyzing...";
            OrderStatusLabel.TextColor = Colors.Purple;

            var analysis = await _aiService.AnalyseAsync(aiEndpoint, raw, catalog);
            if (!string.IsNullOrWhiteSpace(analysis.CustomerName))
                CustomerNameEntry.Text = analysis.CustomerName;
            if (!string.IsNullOrWhiteSpace(analysis.CustomerPhone))
                CustomerPhoneEntry.Text = analysis.CustomerPhone;

            _order.Lines.Clear();
            foreach (var line in analysis.Lines)
            {
                var matched = line.ProductId.HasValue ? catalog.FirstOrDefault(p => p.Id == line.ProductId.Value) : null;
                _order.Lines.Add(new OrderCardLineViewModel
                {
                    Name = matched?.Name ?? line.Name ?? line.Text,
                    SourceText = line.Text,
                    Quantity = line.Quantity,
                    Price = matched?.WholesalePrice ?? 50.00m,
                    Barcode = matched?.Barcode ?? "",
                    LowConfidence = line.Confidence < 0.8 || matched == null
                });
            }

            _order.Status = _order.Lines.Any(l => l.LowConfidence) ? MobileOrderStatus.NeedsReview : MobileOrderStatus.ReadyToConfirm;
            UpdateStatusLabel();
            UpdateTotals();
            _onUpdated(_order);
            await DisplayAlert("AI Complete", $"Mapped {_order.Lines.Count} items from chat text.", "OK");
        }
        catch (Exception ex)
        {
            _order.Status = MobileOrderStatus.Failed;
            UpdateStatusLabel();
            await DisplayAlert("AI Error", ex.Message, "OK");
        }
    }

    private async void OnAddLineClicked(object sender, EventArgs e)
    {
        string name = AddNameEntry.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
        {
            await DisplayAlert("Missing Item", "Enter item name or Sobisco product code.", "OK");
            return;
        }

        decimal qty = 1;
        if (!decimal.TryParse(AddQtyEntry.Text?.Trim(), out qty) || qty <= 0) qty = 1;

        var catalog = await SobiscoCatalogStore.GetCatalogAsync();
        var matched = catalog.FirstOrDefault(p =>
            string.Equals(p.Code, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Barcode, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        decimal price = matched?.WholesalePrice ?? 0m;
        if (decimal.TryParse(AddPriceEntry.Text?.Trim(), out var pEntered) && pEntered > 0)
            price = pEntered;
        else if (price == 0m)
            price = 50.00m;

        _order.Lines.Add(new OrderCardLineViewModel
        {
            Name = matched?.Name ?? name,
            SourceText = name,
            Quantity = qty,
            Price = price,
            Barcode = matched?.Barcode ?? "",
            LowConfidence = false
        });

        AddNameEntry.Text = "";
        AddQtyEntry.Text = "1";
        AddPriceEntry.Text = "";

        UpdateTotals();
        _onUpdated(_order);
    }

    private void OnDecreaseQtyClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardLineViewModel line)
        {
            if (line.Quantity > 1)
            {
                line.Quantity -= 1;
                UpdateTotals();
                _onUpdated(_order);
            }
        }
    }

    private void OnIncreaseQtyClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardLineViewModel line)
        {
            line.Quantity += 1;
            UpdateTotals();
            _onUpdated(_order);
        }
    }

    private void OnRemoveLineClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is OrderCardLineViewModel line)
        {
            _order.Lines.Remove(line);
            UpdateTotals();
            _onUpdated(_order);
        }
    }

    private async void OnSaveOrderClicked(object sender, EventArgs e)
    {
        SaveCurrentState();
        await DisplayAlert("Saved", "Order saved successfully.", "OK");
        await Navigation.PopAsync();
    }

    private void SaveCurrentState()
    {
        _order.CustomerName = CustomerNameEntry.Text?.Trim() ?? "Customer";
        _order.CustomerPhone = CustomerPhoneEntry.Text?.Trim() ?? "";
        _order.RawText = RawTextEditor.Text?.Trim() ?? "";
        _order.Status = _order.Lines.Any(l => l.LowConfidence) ? MobileOrderStatus.NeedsReview : MobileOrderStatus.ReadyToConfirm;
        _order.NotifyTotalsChanged();
        _onUpdated(_order);
    }

    private async void OnSendToPcClicked(object sender, EventArgs e)
    {
        SaveCurrentState();
        await SendToPcInternal(autoPrint: false);
    }

    private async void OnPrintClicked(object sender, EventArgs e)
    {
        SaveCurrentState();
        await SendToPcInternal(autoPrint: true);
    }

    private async Task SendToPcInternal(bool autoPrint)
    {
        if (_order.Lines.Count == 0)
        {
            await DisplayAlert("Empty Order", "Cannot send an empty order.", "OK");
            return;
        }

        var payload = new ImportBillPayload
        {
            CustomerName = _order.CustomerName,
            CustomerPhone = _order.CustomerPhone,
            TotalAmount = _order.TotalAmount,
            CashAmount = _order.TotalAmount,
            AutoPrint = autoPrint,
            Notes = $"From Mobile Order Chat #{_order.Number}",
            Items = _order.Lines.Select(l => new ImportBillItemDto
            {
                Name = l.Name,
                Quantity = l.Quantity,
                Price = l.Price,
                Barcode = l.Barcode
            }).ToList()
        };

        if (_client == null || !_client.IsConnected)
        {
            bool loadLocal = await DisplayAlert(
                "PC Not Connected",
                "Phone is not connected to PC POS over Wi-Fi. Load this into the phone's bill tab?",
                "Load in Phone Bill", "Cancel");

            if (loadLocal && _importCallback != null)
            {
                _importCallback(payload);
                await Navigation.PopToRootAsync();
            }
            return;
        }

        await _client.SendMessageAsync(MessageTypes.ImportBill, payload);
        _order.Status = MobileOrderStatus.Confirmed;
        _order.NotifyTotalsChanged();
        _onUpdated(_order);

        string action = autoPrint ? "imported and printed on PC POS" : "imported into PC POS";
        await DisplayAlert("Success", $"Order #{_order.Number} ({_order.CustomerName}) {action}!", "OK");
        await Navigation.PopAsync();
    }
}
