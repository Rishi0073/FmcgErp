using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Sales;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Read-only history, in two shapes: what one customer has bought, and what one product has
/// actually sold at. Both are built from completed bills — nothing here can change a past sale,
/// and a permanent price change belongs in Product Management, not in this window.
/// </summary>
public partial class HistoryDialog : Window
{
    private HistoryDialog()
    {
        InitializeComponent();
    }

    /// <summary>What this customer has bought before, newest first.</summary>
    public static HistoryDialog ForCustomer(
        string customerName, IReadOnlyList<PurchaseLine> purchases)
    {
        var dialog = new HistoryDialog
        {
            Title = $"History — {customerName}",
        };

        dialog.TitleText.Text = customerName;
        dialog.SubtitleText.Text =
            "What this customer has bought before, and what they were charged. " +
            "Shown for reference only — nothing here changes the current bill.";

        dialog.AddColumn("DATE", "SoldAtUtc", 110, format: "dd MMM yyyy");
        dialog.AddColumn("PRODUCT", "ProductName", 0);
        dialog.AddColumn("QTY", "Quantity", 80, numeric: true, format: "0.###");
        dialog.AddColumn("RATE", "UnitPrice", 100, numeric: true, format: "N2");
        dialog.AddColumn("TOTAL", "LineTotal", 110, numeric: true, format: "N2");
        dialog.AddColumn("BILL", "InvoiceNumber", 160);

        dialog.Bind(purchases);
        return dialog;
    }

    /// <summary>Every rate this product has actually sold at, with the current bands above.</summary>
    public static HistoryDialog ForProduct(
        ProductLookup product, IReadOnlyList<PriceHistoryEntry> history)
    {
        var dialog = new HistoryDialog
        {
            Title = $"Price history — {product.Name}",
        };

        dialog.TitleText.Text = product.Name;
        dialog.SubtitleText.Text =
            "Prices this product has actually been sold at, taken from completed bills.";

        dialog.CurrentPricesCard.Visibility = Visibility.Visible;
        dialog.WholesaleText.Text = product.WholesalePrice.ToString("N2");
        dialog.RetailText.Text = product.RetailPrice.ToString("N2");
        dialog.FeriwalaText.Text = product.FeriwalaPrice.ToString("N2");

        dialog.AddColumn("DATE", "SoldAtUtc", 110, format: "dd MMM yyyy");
        dialog.AddColumn("CUSTOMER", "CustomerName", 0);
        dialog.AddColumn("QTY", "Quantity", 80, numeric: true, format: "0.###");
        dialog.AddColumn("PRICE", "UnitPrice", 110, numeric: true, format: "N2");
        dialog.AddColumn("BILL", "InvoiceNumber", 160);

        dialog.Bind(history);
        return dialog;
    }

    private void Bind(System.Collections.IEnumerable rows)
    {
        Grid.ItemsSource = rows;

        var empty = !rows.GetEnumerator().MoveNext();
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="width">0 means take the remaining space.</param>
    private void AddColumn(string header, string path, double width,
        bool numeric = false, string? format = null)
    {
        var binding = new Binding(path);
        if (format is not null) binding.StringFormat = format;

        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = binding,
            Width = width <= 0
                ? new DataGridLength(1, DataGridLengthUnitType.Star)
                : new DataGridLength(width),
        };

        if (numeric)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty,
                HorizontalAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.FontFamilyProperty,
                new System.Windows.Media.FontFamily("Consolas")));
            column.ElementStyle = style;
        }

        Grid.Columns.Add(column);
    }

    /// <summary>Shows the dialog owned by the billing window, so it sits over the bill.</summary>
    public void ShowDialogOver(Window? owner)
    {
        if (owner is not null) Owner = owner;
        ShowDialog();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
