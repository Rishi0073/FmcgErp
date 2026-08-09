using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Asks how much of a product to add. Opens with the quantity pre-selected so the cashier can
/// type over it and press Enter without ever reaching for the mouse.
/// </summary>
public partial class QuantityDialog : Window
{
    private readonly ProductLookup _product;

    public QuantityDialog(ProductLookup product, decimal suggestedPrice, decimal initialQuantity = 1m)
    {
        InitializeComponent();

        _product = product;

        ProductNameText.Text = product.Name;
        ProductMetaText.Text = BuildMeta(product);

        QuantityLabel.Text = product.IsWeighed ? $"WEIGHT ({product.UomCode})" : "QUANTITY";
        QuantityBox.Text = Format(initialQuantity, product);
        RateBox.Text = suggestedPrice.ToString("0.00", CultureInfo.InvariantCulture);

        QuickWeightPanel.Visibility = product.IsWeighed ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            QuantityBox.Focus();
            QuantityBox.SelectAll();
        };

        Recalculate();
    }

    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }

    private static string BuildMeta(ProductLookup p)
    {
        var parts = new List<string> { p.Sku };

        if (!string.IsNullOrWhiteSpace(p.BrandName)) parts.Add(p.BrandName!);
        parts.Add($"MRP {p.Mrp:0.00}");
        parts.Add($"In stock: {p.StockOnHand:0.###} {p.UomCode}");

        return string.Join("   ·   ", parts);
    }

    private static string Format(decimal value, ProductLookup product) =>
        product.IsWeighed
            ? value.ToString("0.###", CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);

    private void OnQuickWeightClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;

        QuantityBox.Text = tag;
        QuantityBox.Focus();
        QuantityBox.SelectAll();
        Recalculate();
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e) => Recalculate();

    private void Recalculate()
    {
        // The handler can fire while XAML is still wiring up the later controls.
        if (AmountText is null || AddButton is null) return;

        var quantity = Parse(QuantityBox.Text);
        var rate = Parse(RateBox.Text);

        AmountText.Text = Money.Round(quantity * rate).ToString("N2");

        var valid = quantity > 0m && rate >= 0m;
        AddButton.IsEnabled = valid;

        if (!valid)
        {
            Warn("Enter a quantity greater than zero.");
        }
        else if (quantity > _product.StockOnHand)
        {
            // Not blocked: shops routinely bill stock that has arrived but is not yet entered.
            Warn($"Only {_product.StockOnHand:0.###} {_product.UomCode} in stock — "
                 + "this will take the balance negative.");
        }
        else
        {
            WarningText.Visibility = Visibility.Collapsed;
        }
    }

    private void Warn(string message)
    {
        WarningText.Text = message;
        WarningText.Visibility = Visibility.Visible;
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var quantity = Parse(QuantityBox.Text);
        var rate = Parse(RateBox.Text);

        if (quantity <= 0m) return;

        Quantity = quantity;
        UnitPrice = rate;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(string? text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
        && value >= 0m
            ? value
            : 0m;
}
