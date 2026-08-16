using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

/// <summary>Manages the set of barcodes that all ring up one product.</summary>
public partial class BarcodeDialog : Window
{
    private readonly IProductService _products;
    private readonly ISessionService _session;
    private readonly int _productId;

    private readonly ObservableCollection<Row> _rows = new();

    public BarcodeDialog(int productId, string productName)
    {
        InitializeComponent();

        _products = App.Services.GetRequiredService<IProductService>();
        _session = App.Services.GetRequiredService<ISessionService>();
        _productId = productId;

        ProductText.Text = productName;
        Grid.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => UpdateEmptyState();

        Loaded += async (_, _) =>
        {
            EntryBox.Focus();
            await ReloadAsync();
        };
    }

    /// <summary>True if anything changed, so the caller knows to refresh its list.</summary>
    public bool Changed { get; private set; }

    private sealed class Row : INotifyPropertyChanged
    {
        public int Id { get; init; }
        public string Barcode { get; set; } = "";
        public string Status { get; init; } = Tr.Get("Barcode_Active") ?? "Active";

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private async Task ReloadAsync()
    {
        try
        {
            var barcodes = await _products.GetBarcodesAsync(_productId);

            _rows.Clear();
            foreach (var b in barcodes)
                _rows.Add(new Row { Id = b.Id, Barcode = b.Barcode, Status = Tr.Get("Barcode_Active") ?? "Active" });

            UpdateEmptyState();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load barcodes for product {Id}", _productId);
            ShowError(ex.Message);
        }
    }

    private void UpdateEmptyState() =>
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private async void OnEntryKeyDown(object sender, KeyEventArgs e)
    {
        // A scanner ends its burst with Enter, so scanning simply adds the code.
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        await AddAsync();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e) => await AddAsync();

    private async Task AddAsync()
    {
        var text = EntryBox.Text.Trim();
        if (text.Length == 0) return;

        ClearError();
        try
        {
            var added = await _products.AddBarcodeAsync(_session.CompanyId, _productId, text);
            _rows.Add(new Row { Id = added.Id, Barcode = added.Barcode });

            Changed = true;
            EntryBox.Clear();
            EntryBox.Focus();
        }
        catch (BarcodeInUseException ex)
        {
            // Naming the owner is the whole point: it stops a duplicate product being created.
            ShowError(ex.Message);
            EntryBox.SelectAll();
            EntryBox.Focus();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not add barcode {Barcode}", text);
            ShowError(ex.Message);
        }
    }

    private async void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.Row.Item is not Row row) return;
        if (e.EditingElement is not TextBox box) return;

        var text = box.Text.Trim();
        if (text.Length == 0 || text == row.Barcode) return;

        ClearError();
        try
        {
            await _products.UpdateBarcodeAsync(_session.CompanyId, row.Id, text);
            row.Barcode = text;
            Changed = true;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            await ReloadAsync();
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row }) return;

        if (MessageBox.Show(this,
                Tr.Get("Barcode_RemoveConfirm").Replace("{Barcode}", row.Barcode),
                Tr.Get("Barcode_RemoveTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _products.RemoveBarcodeAsync(row.Id);
            _rows.Remove(row);
            Changed = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not remove barcode {Id}", row.Id);
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError() => ErrorText.Visibility = Visibility.Collapsed;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
