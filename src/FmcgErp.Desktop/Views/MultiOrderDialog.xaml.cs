using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Orders;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public sealed class DetectedShopPreview
{
    public int Index { get; set; }
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public int EstimatedItemCount { get; set; }
    public string EstimatedItemCountText => $"~{EstimatedItemCount}";
    public string PreviewText { get; set; } = "";
    public string FullText { get; set; } = "";
}

public partial class MultiOrderDialog : Window
{
    private readonly OrdersViewModel _vm;

    public MultiOrderDialog() : this(App.Services.GetRequiredService<OrdersViewModel>()) { }

    public MultiOrderDialog(OrdersViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        Loaded += (_, _) =>
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text) && MultiOrderSplitter.Split(text).Count > 1)
                    {
                        RawTextBox.Text = text;
                    }
                }
            }
            catch
            {
                // Clipboard access might fail on some system configurations; safely ignore.
            }
        };
    }

    public int CreatedCount { get; private set; }
    public bool TriggerAiProcessing { get; private set; }

    private void OnRawTextChanged(object sender, TextChangedEventArgs e)
    {
        var text = RawTextBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShopsGrid.ItemsSource = null;
            ShopCountBadge.Text = "0 shops";
            CreateDraftsButton.IsEnabled = false;
            CreateAndReadButton.IsEnabled = false;
            CreateDraftsButton.Content = "Create Drafts";
            CreateAndReadButton.Content = "Create & Read with AI";
            StatusMessage.Text = "Paste the WhatsApp text on the left to begin.";
            return;
        }

        var splits = MultiOrderSplitter.Split(text);
        if (splits.Count == 0)
        {
            ShopsGrid.ItemsSource = null;
            ShopCountBadge.Text = "0 shops";
            CreateDraftsButton.IsEnabled = false;
            CreateAndReadButton.IsEnabled = false;
            StatusMessage.Text = "No shops could be identified in the text. Ensure each shop has a name, number, or separator.";
            return;
        }

        var previews = splits.Select((s, idx) => new DetectedShopPreview
        {
            Index = idx + 1,
            CustomerName = string.IsNullOrWhiteSpace(s.CustomerName) ? "—" : s.CustomerName,
            CustomerPhone = string.IsNullOrWhiteSpace(s.CustomerPhone) ? "—" : s.CustomerPhone,
            EstimatedItemCount = s.EstimatedItemCount,
            PreviewText = s.Text.Replace("\r", "").Replace("\n", "  ·  ").Trim(),
            FullText = s.Text.Trim(),
        }).ToList();

        ShopsGrid.ItemsSource = previews;
        if (previews.Count > 0) ShopsGrid.SelectedIndex = 0;

        ShopCountBadge.Text = $"{previews.Count} shop{(previews.Count == 1 ? "" : "s")}";
        CreateDraftsButton.Content = $"Create {previews.Count} Draft{(previews.Count == 1 ? "" : "s")}";
        CreateAndReadButton.Content = $"Create & Read {previews.Count} with AI";
        CreateDraftsButton.IsEnabled = true;
        CreateAndReadButton.IsEnabled = true;
        StatusMessage.Text = $"Detected {previews.Count} shop order(s). Ready to import.";
    }

    private void OnPasteClipboardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                RawTextBox.Text = Clipboard.GetText();
            }
        }
        catch
        {
            // Clipboard access fallback
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async void OnCreateDraftsClick(object sender, RoutedEventArgs e)
    {
        await ExecuteImportAsync(startAi: false);
    }

    private async void OnCreateAndReadClick(object sender, RoutedEventArgs e)
    {
        await ExecuteImportAsync(startAi: true);
    }

    private async Task ExecuteImportAsync(bool startAi)
    {
        CreateDraftsButton.IsEnabled = false;
        CreateAndReadButton.IsEnabled = false;
        StatusMessage.Text = "Importing orders…";

        try
        {
            var count = await _vm.ImportMultiOrderBatchAsync(RawTextBox.Text, autoProcessWithAi: startAi);
            CreatedCount = count;
            TriggerAiProcessing = startAi;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Failed to import: {ex.Message}";
            CreateDraftsButton.IsEnabled = true;
            CreateAndReadButton.IsEnabled = true;
        }
    }
}
