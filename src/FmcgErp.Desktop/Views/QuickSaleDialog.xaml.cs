using System.Windows;
using FmcgErp.Desktop.Localization;
using System.Windows.Input;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// An urgent item with no catalogue record behind it. Opens on the Price box, because the name
/// is optional and most Quick Sales never get one.
/// </summary>
public partial class QuickSaleDialog : Window
{
    public QuickSaleDialog()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            PriceBox.Focus();
            PriceBox.SelectAll();
        };
    }

    public string? ItemName { get; private set; }
    public decimal Price { get; private set; }
    public decimal Quantity { get; private set; } = 1m;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        TryAdd();
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => TryAdd();

    private void TryAdd()
    {
        ErrorText.Visibility = Visibility.Collapsed;

        if (!decimal.TryParse(PriceBox.Text, out var price) || price <= 0m)
        {
            ShowError(Tr.Get("QuickSale_ErrorPrice"));
            PriceBox.Focus();
            PriceBox.SelectAll();
            return;
        }

        if (!decimal.TryParse(QuantityBox.Text, out var quantity) || quantity <= 0m)
        {
            ShowError(Tr.Get("QuickSale_ErrorQuantity"));
            QuantityBox.Focus();
            QuantityBox.SelectAll();
            return;
        }

        ItemName = string.IsNullOrWhiteSpace(NameBox.Text) ? null : NameBox.Text.Trim();
        Price = price;
        Quantity = quantity;

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
