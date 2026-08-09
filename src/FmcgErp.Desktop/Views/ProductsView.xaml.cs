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
        };
    }
}
