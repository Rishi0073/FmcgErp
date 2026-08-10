using System.Windows;
using System.Windows.Controls;
using FmcgErp.Desktop.ViewModels;

namespace FmcgErp.Desktop.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();

        // DataGrid columns sit outside the visual tree, so their Visibility has to be set in
        // code rather than bound.
        Loaded += (_, _) =>
        {
            var visibility = (DataContext as ProductsViewModel)?.IsGstEnabled == true
                ? Visibility.Visible
                : Visibility.Collapsed;

            HsnColumn.Visibility = visibility;
            GstRateColumn.Visibility = visibility;

            ApplyPriceLevelNames();
        };
    }

    /// <summary>
    /// Labels the three price columns with the owner's own names. Retail / Wholesale / Feriwala
    /// are never shown, here or anywhere else — the customer's band is internal.
    /// </summary>
    private void ApplyPriceLevelNames()
    {
        if (DataContext is not ProductsViewModel vm) return;

        Level1Column.Header = vm.PriceLevel1Name.ToUpperInvariant();
        Level2Column.Header = vm.PriceLevel2Name.ToUpperInvariant();
        Level3Column.Header = vm.PriceLevel3Name.ToUpperInvariant();
    }

    private async void OnBarcodesClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProductRow row }) return;
        if (DataContext is not ProductsViewModel vm) return;

        var dialog = new BarcodeDialog(row.Id, row.Name) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();

        // Reload so the primary code and the "+n more" badge stay truthful.
        if (dialog.Changed) await vm.LoadAsync();
    }
}
