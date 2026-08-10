using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Serilog;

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
        if (dialog.ShowDialog() == true) await Vm.LoadAsync();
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

    // ───────────────────────── csv ─────────────────────────

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var picker = new OpenFileDialog
        {
            Title = "Import products",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
        };

        if (picker.ShowDialog() != true) return;

        try
        {
            var csv = App.Services.GetRequiredService<IProductCsvService>();
            var result = await csv.ImportAsync(Vm.CompanyId, picker.FileName);
            await Vm.LoadAsync();

            var summary = $"Added {result.Imported}, updated {result.Updated}.";

            if (result.Failed > 0)
            {
                // Show the first few problems rather than a wall of text; the rest are logged.
                var shown = string.Join("\n", result.Errors.Take(10));
                var more = result.Failed > 10 ? $"\n…and {result.Failed - 10} more." : "";

                foreach (var error in result.Errors) Log.Warning("CSV import: {Error}", error);

                MessageBox.Show(Window.GetWindow(this),
                    $"{summary}\n\n{result.Failed} row(s) were skipped:\n\n{shown}{more}",
                    "Import finished", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(Window.GetWindow(this), summary,
                    "Import finished", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "CSV import failed");
            MessageBox.Show(Window.GetWindow(this),
                $"The file could not be imported.\n\n{ex.Message}",
                "Import failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var picker = new SaveFileDialog
        {
            Title = "Export products",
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
                $"The file could not be written.\n\n{ex.Message}",
                "Export failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnTemplateClick(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog
        {
            Title = "Save import template",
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
