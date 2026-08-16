using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Serilog;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();
    }

    private ProductsViewModel? Vm => DataContext as ProductsViewModel;

    // ───────────────────────── add / edit ─────────────────────────

    private async void OnAddClick(object sender, RoutedEventArgs e) => await OpenAsync(null);

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProductRow row }) await OpenAsync(row.Id);
    }

    private async void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: ProductRow row }) await OpenAsync(row.Id);
    }

    private async Task OpenAsync(int? productId)
    {
        if (Vm is null) return;

        var dialog = new ProductDialog(productId) { Owner = Window.GetWindow(this) };
        var saved = dialog.ShowDialog() == true;

        // The duplicate check can send us straight into the product that already exists.
        if (!saved && dialog.OpenInstead is int existingId)
        {
            await OpenAsync(existingId);
            return;
        }

        if (saved) await Vm.LoadAsync();
    }

    /// <summary>
    /// Deletes a product outright, but only when it has never been billed. Anything with history
    /// is steered to Disable so old bills and reports stay intact.
    /// </summary>
    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProductRow row }) return;
        if (Vm is null) return;

        var products = App.Services.GetRequiredService<IProductService>();
        var companyId = App.Services.GetRequiredService<ISessionService>().CompanyId;
        var owner = Window.GetWindow(this);

        if (!await products.CanDeleteAsync(row.Id))
        {
            MessageBox.Show(owner,
                Tr.Get("Product_DeleteBilledError").Replace("{Name}", row.Name),
                Tr.Get("Product_CannotDelete"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(owner,
                Tr.Get("Product_DeleteConfirm").Replace("{Name}", row.Name),
                Tr.Get("Product_DeleteTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await products.DeleteAsync(row.Id);
            await Vm.LoadAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not delete product {Id}", row.Id);
            MessageBox.Show(owner, ex.Message, Tr.Get("Product_CannotDelete"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnBarcodesClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProductRow row }) return;
        if (Vm is null) return;

        var dialog = new BarcodeDialog(row.Id, row.Name) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();

        // Reload so the primary code and the "+n more" badge stay truthful.
        if (dialog.Changed) await Vm.LoadAsync();
    }

    // ───────────────────────── csv & tools ─────────────────────────

    private async void OnTransliterateClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var dialog = new BulkTransliterateDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            await Vm.LoadAsync();
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var picker = new OpenFileDialog
        {
            Title = Tr.Get("Product_ImportCsvTitle"),
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
        };

        if (picker.ShowDialog() != true) return;

        try
        {
            var csv = App.Services.GetRequiredService<IProductCsvService>();

            // Work out the whole plan first and show it — nothing is written until the owner
            // has seen what the file would do.
            var plans = await csv.PreviewAsync(Vm.CompanyId, picker.FileName);

            var preview = new CsvPreviewDialog(plans) { Owner = Window.GetWindow(this) };
            if (preview.ShowDialog() != true) return;

            var result = await csv.ApplyAsync(Vm.CompanyId, plans);
            await Vm.LoadAsync();

            foreach (var error in result.Errors) Log.Warning("CSV import: {Error}", error);

            MessageBox.Show(Window.GetWindow(this),
                Tr.Get("Product_ImportSuccessMsg").Replace("{Imported}", result.Imported.ToString()).Replace("{Updated}", result.Updated.ToString()) +
                (result.Failed > 0 ? "\n\n" + Tr.Get("Product_ImportFailedCount").Replace("{Failed}", result.Failed.ToString()) : ""),
                Tr.Get("Product_ImportSuccessTitle"), MessageBoxButton.OK,
                result.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "CSV import failed");
            MessageBox.Show(Window.GetWindow(this),
                Tr.Get("Product_ImportFailedMsg").Replace("{Error}", ex.Message),
                Tr.Get("Product_ImportFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var picker = new SaveFileDialog
        {
            Title = Tr.Get("Product_ExportCsvTitle"),
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"products-{DateTime.Now:yyyy-MM-dd}.csv",
        };

        if (picker.ShowDialog() != true) return;

        try
        {
            var csv = App.Services.GetRequiredService<IProductCsvService>();
            await csv.ExportAsync(Vm.CompanyId, picker.FileName);
            Reveal(picker.FileName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "CSV export failed");
            MessageBox.Show(Window.GetWindow(this),
                Tr.Get("Product_ExportFailedMsg").Replace("{Error}", ex.Message),
                Tr.Get("Product_ExportFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnTemplateClick(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog
        {
            Title = Tr.Get("Product_SaveTemplateTitle"),
            Filter = "CSV files (*.csv)|*.csv",
            FileName = "product-import-template.csv",
        };

        if (picker.ShowDialog() != true) return;

        try
        {
            var csv = App.Services.GetRequiredService<IProductCsvService>();
            await csv.WriteTemplateAsync(picker.FileName);
            Reveal(picker.FileName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not write CSV template");
        }
    }

    /// <summary>Opens Explorer with the file selected, so the owner can find what was written.</summary>
    private static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not reveal {Path}", path);
        }
    }
}
