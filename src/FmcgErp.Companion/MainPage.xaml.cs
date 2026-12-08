using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion;

public partial class MainPage : ContentPage
{
    private readonly IBluetoothClient? _bluetoothClient;
    private int _currentVersion = 0;
    private string _currentBillId = "";
    private const string SavedIpKey = "POS_SERVER_IP";
    
    public ObservableCollection<BillItemViewModel> BillItems { get; } = new();

    public MainPage(IBluetoothClient? bluetoothClient = null)
    {
        InitializeComponent();
        _bluetoothClient = bluetoothClient;
        
        BillItemsList.ItemsSource = BillItems;

        string savedIp = Preferences.Default.Get(SavedIpKey, "192.168.1.");
        IPEntry.Text = savedIp;
        
        if (_bluetoothClient != null)
        {
            _bluetoothClient.MessageReceived += OnMessageReceived;
            _bluetoothClient.ErrorOccurred += OnErrorOccurred;
            _bluetoothClient.Disconnected += OnDisconnected;
        }
        else
        {
            StatusLabel.Text = "Network / Bluetooth Not Supported";
            ConnectButton.IsEnabled = false;
        }

        RecalculateTotals();
    }

    private void OnSaveIpClicked(object sender, EventArgs e)
    {
        string ip = IPEntry.Text?.Trim() ?? "";
        if (!string.IsNullOrEmpty(ip))
        {
            Preferences.Default.Set(SavedIpKey, ip);
            DisplayAlert("Saved", $"POS IP {ip} saved as default.", "OK");
        }
    }

    private void OnMessageReceived(object? sender, BluetoothMessage msg)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (msg.Type == MessageTypes.ImportSuccess)
            {
                var success = JsonSerializer.Deserialize<ImportSuccessPayload>(msg.Payload);
                if (success != null)
                {
                    string title = success.Printed ? "🖨️ Bill Saved & Printed on PC" : "📥 Imported to PC Counter";
                    await DisplayAlert(title, $"{success.Message}\nInvoice: {success.InvoiceNumber}", "OK");
                }
            }
            else if (msg.Type == MessageTypes.BillUpdate)
            {
                var update = JsonSerializer.Deserialize<BillUpdatePayload>(msg.Payload);
                if (update != null)
                {
                    _currentVersion = update.Version;
                    _currentBillId = update.BillId;

                    BillItems.Clear();
                    foreach (var item in update.Items)
                    {
                        BillItems.Add(new BillItemViewModel
                        {
                            ItemId = item.Id,
                            Name = item.Name,
                            Quantity = item.Quantity,
                            Price = item.Price,
                            IsSelected = item.IsSelected
                        });
                    }
                    RecalculateTotals();
                }
            }
        });
    }

    private void OnErrorOccurred(object? sender, string error)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await DisplayAlert("Connection Error", error, "OK");
            UpdateConnectionUI(false);
        });
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() => UpdateConnectionUI(false));
    }

    private async void OnConnectClicked(object sender, EventArgs e)
    {
        if (_bluetoothClient == null) return;

        if (_bluetoothClient.IsConnected)
        {
            _bluetoothClient.Disconnect();
            UpdateConnectionUI(false);
        }
        else
        {
            StatusLabel.Text = "Connecting to PC...";
            ConnectButton.IsEnabled = false;
            
            string ipAddress = IPEntry.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(ipAddress))
            {
                await DisplayAlert("Error", "Please enter the POS PC IP Address", "OK");
                UpdateConnectionUI(false);
                return;
            }

            Preferences.Default.Set(SavedIpKey, ipAddress);
            bool success = await _bluetoothClient.ConnectAsync(ipAddress);
            UpdateConnectionUI(success);
        }
    }

    private void UpdateConnectionUI(bool isConnected)
    {
        if (isConnected)
        {
            StatusLabel.Text = "● Connected to PC POS";
            StatusLabel.TextColor = Colors.Green;
            ConnectButton.Text = "Disconnect";
        }
        else
        {
            StatusLabel.Text = "○ Disconnected from PC POS";
            StatusLabel.TextColor = Colors.Gray;
            ConnectButton.Text = "Connect PC";
        }
        ConnectButton.IsEnabled = true;
    }

    // ───────────────────────── IMPORT BILL FILE ─────────────────────────
    private async void OnImportFileClicked(object sender, EventArgs e)
    {
        try
        {
            var customFileType = new FilePickerFileType(new System.Collections.Generic.Dictionary<DevicePlatform, System.Collections.Generic.IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "application/json", "text/csv", "text/plain", "*/*" } },
                { DevicePlatform.WinUI, new[] { ".json", ".csv", ".txt" } },
            });

            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select Bill or Order File (.json, .csv, .txt)",
                FileTypes = customFileType
            });

            if (result == null) return;

            using var stream = await result.OpenReadAsync();
            using var reader = new StreamReader(stream);
            string fileContent = await reader.ReadToEndAsync();

            if (string.IsNullOrWhiteSpace(fileContent))
            {
                await DisplayAlert("Empty File", "The selected file is empty.", "OK");
                return;
            }

            string ext = Path.GetExtension(result.FileName).ToLowerInvariant();
            int importedCount = 0;

            if (ext == ".json" || fileContent.TrimStart().StartsWith("{") || fileContent.TrimStart().StartsWith("["))
            {
                importedCount = ParseJsonBill(fileContent);
            }
            else if (ext == ".csv" || fileContent.Contains(","))
            {
                importedCount = ParseCsvBill(fileContent);
            }
            else
            {
                importedCount = ParseChatOrderText(fileContent);
            }

            RecalculateTotals();
            await DisplayAlert("Bill Ready in Phone", $"Successfully imported {importedCount} items from {result.FileName}.\nReview the lines below and tap 'Import to PC' or 'Import & Print'.", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Import Failed", $"Could not parse bill file:\n{ex.Message}", "OK");
        }
    }

    private int ParseJsonBill(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int count = 0;

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("customerName", out var cName) || root.TryGetProperty("CustomerName", out cName))
            {
                CustomerNameEntry.Text = cName.GetString() ?? "Cash Customer";
            }
            if (root.TryGetProperty("customerPhone", out var cPhone) || root.TryGetProperty("CustomerPhone", out cPhone))
            {
                CustomerPhoneEntry.Text = cPhone.GetString() ?? "";
            }

            JsonElement itemsElement;
            if (root.TryGetProperty("items", out itemsElement) || root.TryGetProperty("Items", out itemsElement) || root.TryGetProperty("lines", out itemsElement))
            {
                foreach (var item in itemsElement.EnumerateArray())
                {
                    string name = item.TryGetProperty("name", out var n) || item.TryGetProperty("Name", out n) ? n.GetString() ?? "Item" : "Item";
                    decimal qty = item.TryGetProperty("quantity", out var q) || item.TryGetProperty("Quantity", out q) ? q.GetDecimal() : 1m;
                    decimal price = item.TryGetProperty("price", out var p) || item.TryGetProperty("Price", out p) ? p.GetDecimal() : 0m;
                    string? barcode = item.TryGetProperty("barcode", out var b) || item.TryGetProperty("Barcode", out b) ? b.GetString() : null;

                    BillItems.Add(new BillItemViewModel
                    {
                        ItemId = Guid.NewGuid().ToString("N")[..8],
                        Name = name,
                        Quantity = qty,
                        Price = price,
                        Barcode = barcode
                    });
                    count++;
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                string name = item.TryGetProperty("name", out var n) || item.TryGetProperty("Name", out n) ? n.GetString() ?? "Item" : "Item";
                decimal qty = item.TryGetProperty("quantity", out var q) || item.TryGetProperty("Quantity", out q) ? q.GetDecimal() : 1m;
                decimal price = item.TryGetProperty("price", out var p) || item.TryGetProperty("Price", out p) ? p.GetDecimal() : 0m;
                string? barcode = item.TryGetProperty("barcode", out var b) || item.TryGetProperty("Barcode", out b) ? b.GetString() : null;

                BillItems.Add(new BillItemViewModel
                {
                    ItemId = Guid.NewGuid().ToString("N")[..8],
                    Name = name,
                    Quantity = qty,
                    Price = price,
                    Barcode = barcode
                });
                count++;
            }
        }

        return count;
    }

    private int ParseCsvBill(string csv)
    {
        int count = 0;
        using var reader = new StringReader(csv);
        string? line;
        bool isHeader = true;

        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;

            if (isHeader && (parts[0].Equals("item", StringComparison.OrdinalIgnoreCase) || 
                             parts[0].Equals("product", StringComparison.OrdinalIgnoreCase) || 
                             parts[0].Equals("name", StringComparison.OrdinalIgnoreCase) ||
                             parts[0].Equals("customer", StringComparison.OrdinalIgnoreCase)))
            {
                isHeader = false;
                continue;
            }
            isHeader = false;

            string name = parts[0];
            decimal qty = 1m;
            decimal price = 0m;
            string? barcode = null;

            if (parts.Length > 1 && decimal.TryParse(parts[1], out var parsedQty)) qty = parsedQty;
            if (parts.Length > 2 && decimal.TryParse(parts[2], out var parsedPrice)) price = parsedPrice;
            if (parts.Length > 3) barcode = parts[3];

            BillItems.Add(new BillItemViewModel
            {
                ItemId = Guid.NewGuid().ToString("N")[..8],
                Name = name,
                Quantity = qty,
                Price = price,
                Barcode = barcode
            });
            count++;
        }

        return count;
    }

    private int ParseChatOrderText(string text)
    {
        int count = 0;
        using var reader = new StringReader(text);
        string? line;
        bool firstLine = true;

        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (trimmed.StartsWith("---") || trimmed.StartsWith("===") || trimmed.StartsWith("Date:") || trimmed.StartsWith("Total:"))
                continue;

            // First line might be the shop name (e.g. "Abirami Biscuit Stall")
            if (firstLine && !trimmed.Contains(":") && !trimmed.Contains("box") && !trimmed.Contains("pkt") && !trimmed.StartsWith("SB"))
            {
                CustomerNameEntry.Text = trimmed;
                firstLine = false;
                continue;
            }
            firstLine = false;

            // Format from sobisco_order: "SB013 - MARIE BISCUITS ( 5/- RS) : 1box" or "1box, 2chain"
            if (trimmed.Contains(":"))
            {
                var sideParts = trimmed.Split(new[] { ':' }, 2);
                string itemName = sideParts[0].Trim();
                string qtyPart = sideParts[1].Trim().ToLowerInvariant();

                decimal qty = 0m;
                // Look for Xbox or Xchain
                var boxMatch = System.Text.RegularExpressions.Regex.Match(qtyPart, @"(\d+)\s*box");
                var chainMatch = System.Text.RegularExpressions.Regex.Match(qtyPart, @"(\d+)\s*chain");

                if (boxMatch.Success && decimal.TryParse(boxMatch.Groups[1].Value, out var bVal))
                    qty += bVal;
                if (chainMatch.Success && decimal.TryParse(chainMatch.Groups[1].Value, out var cVal))
                    qty += (cVal / 12m); // default 12 chains/box

                if (qty == 0m)
                {
                    var anyNum = System.Text.RegularExpressions.Regex.Match(qtyPart, @"(\d+)");
                    if (anyNum.Success && decimal.TryParse(anyNum.Groups[1].Value, out var num))
                        qty = num;
                    else
                        qty = 1m;
                }

                // Check rate lookup if known
                decimal price = 0m;
                var rateMatch = System.Text.RegularExpressions.Regex.Match(itemName, @"(\d+)/-");
                if (rateMatch.Success && decimal.TryParse(rateMatch.Groups[1].Value, out var rVal))
                {
                    price = rVal <= 5 ? 534.05m : (rVal <= 10 ? 517.69m : 647.12m);
                }

                BillItems.Add(new BillItemViewModel
                {
                    ItemId = Guid.NewGuid().ToString("N")[..8],
                    Name = itemName,
                    Quantity = qty,
                    Price = price
                });
                count++;
                continue;
            }

            // General pattern fallback: e.g. "Sobisco Marie 10", "Sobisco Sweet Salt 5"
            var parts = trimmed.Split(new[] { ' ', '\t', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            decimal genQty = 1m;
            string genName = trimmed;

            if (decimal.TryParse(parts[^1], out var parsedQty) && parsedQty > 0)
            {
                genQty = parsedQty;
                genName = string.Join(" ", parts.Take(parts.Length - 1));
            }
            else if (parts.Length > 2 && decimal.TryParse(parts[^2], out var parsedQty2))
            {
                genQty = parsedQty2;
                genName = string.Join(" ", parts.Take(parts.Length - 2));
            }

            BillItems.Add(new BillItemViewModel
            {
                ItemId = Guid.NewGuid().ToString("N")[..8],
                Name = genName,
                Quantity = genQty,
                Price = 0m
            });
            count++;
        }

        return count;
    }

    // ───────────────────────── SOBISCO SAMPLE ORDER ─────────────────────────
    private void OnLoadSobiscoSampleClicked(object sender, EventArgs e)
    {
        CustomerNameEntry.Text = "Abirami Biscuit Stall";
        CustomerPhoneEntry.Text = "9820011223";

        BillItems.Clear();
        // Exact products & wholesale rates from Sobisco inventory
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB013",
            Name = "MARIE 5/-",
            Quantity = 10,
            Price = 51.00m,
            Barcode = "SB013"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB026",
            Name = "Double Treat 5/-",
            Quantity = 15,
            Price = 51.00m,
            Barcode = "SB026"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB039",
            Name = "Puff Straw. 5/-",
            Quantity = 35,
            Price = 51.00m,
            Barcode = "SB039"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB075",
            Name = "Cho.Fld.Cook.150/-",
            Quantity = 20,
            Price = 130.00m,
            Barcode = "SB075"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB103",
            Name = "CakeSwisrol cho&van 10/-",
            Quantity = 25,
            Price = 102.00m,
            Barcode = "SB103"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB106",
            Name = "CakeDsireCh&Ch.5/-",
            Quantity = 40,
            Price = 51.00m,
            Barcode = "SB106"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB201",
            Name = "ElaichiToast 10/-",
            Quantity = 25,
            Price = 8.50m,
            Barcode = "SB201"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB201-BOX",
            Name = "Elaichi Toast 10/- 1 BOX",
            Quantity = 2,
            Price = 340.00m,
            Barcode = "4"
        });
        BillItems.Add(new BillItemViewModel
        {
            ItemId = "SB301",
            Name = "YumInst.Noodles5/-",
            Quantity = 12,
            Price = 48.00m,
            Barcode = "SB301"
        });

        RecalculateTotals();
    }

    // ───────────────────────── WHATSAPP ORDER CHAT & WORKSPACE ─────────────────────────
    private async void OnOrderChatClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new Views.OrderChatPage(_bluetoothClient, importedPayload =>
        {
            if (importedPayload != null)
            {
                CustomerNameEntry.Text = importedPayload.CustomerName ?? "Customer";
                CustomerPhoneEntry.Text = importedPayload.CustomerPhone ?? "";
                BillItems.Clear();

                foreach (var i in importedPayload.Items)
                {
                    BillItems.Add(new BillItemViewModel
                    {
                        ItemId = Guid.NewGuid().ToString(),
                        Name = i.Name,
                        Quantity = i.Quantity,
                        Price = i.Price,
                        Barcode = i.Barcode ?? ""
                    });
                }

                RecalculateTotals();
            }
        }));
    }

    private void OnClearBillClicked(object sender, EventArgs e)
    {
        BillItems.Clear();
        CustomerNameEntry.Text = "Cash Customer";
        CustomerPhoneEntry.Text = "";
        RecalculateTotals();
    }

    // ───────────────────────── LINE EDITING ─────────────────────────
    private void OnIncreaseQtyClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is BillItemViewModel item)
        {
            item.Quantity += 1;
            RecalculateTotals();
        }
    }

    private void OnDecreaseQtyClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is BillItemViewModel item)
        {
            if (item.Quantity > 1)
            {
                item.Quantity -= 1;
                RecalculateTotals();
            }
        }
    }

    private void OnRemoveItemClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is BillItemViewModel item)
        {
            BillItems.Remove(item);
            RecalculateTotals();
        }
    }

    private void OnManualAddClicked(object sender, EventArgs e)
    {
        string nameOrBarcode = ManualItemNameEntry.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(nameOrBarcode)) return;

        decimal.TryParse(ManualQtyEntry.Text?.Trim(), out var qty);
        if (qty <= 0) qty = 1;

        decimal.TryParse(ManualRateEntry.Text?.Trim(), out var rate);

        BillItems.Add(new BillItemViewModel
        {
            ItemId = Guid.NewGuid().ToString("N")[..8],
            Name = nameOrBarcode,
            Quantity = qty,
            Price = rate,
            Barcode = nameOrBarcode.All(char.IsDigit) ? nameOrBarcode : null
        });

        ManualItemNameEntry.Text = "";
        ManualQtyEntry.Text = "1";
        ManualRateEntry.Text = "0";
        RecalculateTotals();
    }

    private void RecalculateTotals()
    {
        decimal total = BillItems.Sum(i => i.Total);
        decimal totalQty = BillItems.Sum(i => i.Quantity);

        BillTotalLabel.Text = $"Total: ₹{total:N2}";
        BillItemCountLabel.Text = $"{BillItems.Count} items (Qty: {totalQty})";
    }

    // ───────────────────────── SEND TO PC / PRINT ─────────────────────────
    private async void OnImportToPcClicked(object sender, EventArgs e) => await SendBillToPcAsync(autoPrint: false);
    private async void OnImportAndPrintClicked(object sender, EventArgs e) => await SendBillToPcAsync(autoPrint: true);

    private async Task SendBillToPcAsync(bool autoPrint)
    {
        if (BillItems.Count == 0)
        {
            await DisplayAlert("Bill Empty", "Please add items or import a bill file first.", "OK");
            return;
        }

        if (_bluetoothClient == null || !_bluetoothClient.IsConnected)
        {
            await DisplayAlert("Not Connected to PC", 
                "Please connect to the PC POS first.\nEnter the PC IP Address shown on the POS screen and tap 'Connect PC'.", "OK");
            return;
        }

        var payload = new ImportBillPayload
        {
            CustomerName = CustomerNameEntry.Text?.Trim(),
            CustomerPhone = CustomerPhoneEntry.Text?.Trim(),
            TotalAmount = BillItems.Sum(i => i.Total),
            AutoPrint = autoPrint,
            Items = BillItems.Select(i => new ImportBillItemDto
            {
                Name = i.Name,
                Quantity = i.Quantity,
                Price = i.Price,
                Barcode = i.Barcode
            }).ToList()
        };

        await _bluetoothClient.SendMessageAsync(MessageTypes.ImportBill, payload);

        string action = autoPrint ? "Import & Print command sent to PC" : "Bill sent to PC counter";
        await DisplayAlert("Sent to PC", $"{action}. Check the PC screen or printer.", "OK");
    }
}

public class BillItemViewModel : INotifyPropertyChanged
{
    private decimal _quantity = 1;
    private decimal _price = 0;
    private string _name = "";
    private bool _isSelected;

    public string ItemId { get; set; } = "";

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string? Barcode { get; set; }
    public bool HasBarcode => !string.IsNullOrWhiteSpace(Barcode);

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            _quantity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Total));
        }
    }

    public decimal Price
    {
        get => _price;
        set
        {
            _price = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Total));
        }
    }

    public decimal Total => Quantity * Price;

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); OnPropertyChanged(nameof(BackgroundColor)); }
    }

    public Color BackgroundColor => IsSelected ? Colors.LightSkyBlue : Colors.Transparent;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
