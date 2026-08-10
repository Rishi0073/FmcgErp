using System.Windows;
using FmcgErp.Core.Catalog;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Adds or edits a product. The form is split into Basic information, Pricing, Barcodes and
/// Status so the three prices read as three distinct fields rather than one generic "Price".
/// </summary>
public partial class ProductDialog : Window
{
    private readonly IProductService _products;
    private readonly IProductLookupService _lookup;
    private readonly ISessionService _session;
    private readonly int? _editingId;

    /// <summary>Opens the form ready to create a product.</summary>
    public ProductDialog() : this(null) { }

    /// <summary>Opens the form on an existing product.</summary>
    public ProductDialog(int? productId)
    {
        InitializeComponent();

        _products = App.Services.GetRequiredService<IProductService>();
        _lookup = App.Services.GetRequiredService<IProductLookupService>();
        _session = App.Services.GetRequiredService<ISessionService>();
        _editingId = productId;

        Loaded += async (_, _) =>
        {
            await LoadCategoriesAsync();
            if (_editingId is int id) await LoadProductAsync(id);
            else PrepareForNew();

            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>The saved product, ready to drop onto a bill.</summary>
    public ProductLookup? Saved { get; private set; }

    private void PrepareForNew()
    {
        TitleText.Text = "Add product";
        Title = "Add product";

        InternalBox.Text = "Generated on save";

        // Barcodes are managed per product, which needs an id — so the section only appears
        // once the product exists.
        BarcodeCard.Visibility = Visibility.Collapsed;
    }

    private async Task LoadProductAsync(int id)
    {
        TitleText.Text = "Edit product";
        Title = "Edit product";
        SaveButton.Content = "Save changes";

        var product = await _products.GetAsync(id);
        if (product is null) return;

        NameBox.Text = product.Name;
        WholesaleBox.Text = Format(product.WholesalePrice);
        RetailBox.Text = Format(product.RetailPrice);
        FeriwalaBox.Text = Format(product.FeriwalaPrice);
        CostBox.Text = Format(product.PurchasePrice);
        ActiveCheck.IsChecked = product.IsActive;

        if (product.CategoryId is int categoryId)
        {
            CategoryBox.SelectedItem = (CategoryBox.ItemsSource as IEnumerable<Category>)
                ?.FirstOrDefault(c => c.Id == categoryId);
        }

        await RefreshBarcodesAsync(id);
    }

    private async Task RefreshBarcodesAsync(int id)
    {
        var codes = await _products.GetBarcodesAsync(id);

        var manufacturer = codes
            .Where(c => !c.Barcode.StartsWith(InternalCodeService.Prefix,
                StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Barcode)
            .ToList();

        var internalCode = codes.FirstOrDefault(c =>
            c.Barcode.StartsWith(InternalCodeService.Prefix, StringComparison.OrdinalIgnoreCase));

        BarcodeBox.Text = manufacturer.FirstOrDefault() ?? "";
        BarcodeBox.IsReadOnly = true;
        InternalBox.Text = internalCode?.Barcode ?? "—";
        InternalHint.Text = "Barcodes are managed in the Barcodes section below.";

        BarcodeSummary.Text = codes.Count switch
        {
            0 => "No barcodes yet.",
            1 => $"1 barcode: {codes[0].Barcode}",
            _ => $"{codes.Count} barcodes: {string.Join(", ", codes.Take(3).Select(c => c.Barcode))}"
                 + (codes.Count > 3 ? $" and {codes.Count - 3} more" : ""),
        };
    }

    private async Task LoadCategoriesAsync()
    {
        try
        {
            var factory = App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync();

            CategoryBox.ItemsSource = await db.Categories
                .AsNoTracking()
                .Where(c => c.CompanyId == _session.CompanyId && c.IsActive)
                .OrderBy(c => c.Name)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            // A missing category list must never block creating a product.
            Log.Warning(ex, "Could not load categories");
        }
    }

    private async void OnManageBarcodesClick(object sender, RoutedEventArgs e)
    {
        if (_editingId is not int id) return;

        var dialog = new BarcodeDialog(id, NameBox.Text) { Owner = this };
        dialog.ShowDialog();

        if (dialog.Changed) await RefreshBarcodesAsync(id);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowError("Give the product a name.");
            NameBox.Focus();
            return;
        }

        var retail = ParseOrZero(RetailBox.Text);
        var wholesale = ParseOrZero(WholesaleBox.Text);
        var feriwala = ParseOrZero(FeriwalaBox.Text);

        if (retail <= 0m && wholesale <= 0m && feriwala <= 0m)
        {
            ShowError("Enter at least one price.");
            RetailBox.Focus();
            return;
        }

        var input = new NewProduct
        {
            Name = name,
            RetailPrice = retail,
            WholesalePrice = wholesale,
            FeriwalaPrice = feriwala,
            PurchasePrice = ParseOrZero(CostBox.Text),
            Barcode = BarcodeBox.IsReadOnly ? null : BarcodeBox.Text,
            CategoryId = (CategoryBox.SelectedItem as Category)?.Id,
        };

        SaveButton.IsEnabled = false;
        try
        {
            var id = _editingId;

            if (id is int existing)
            {
                await _products.UpdateAsync(existing, input, ActiveCheck.IsChecked == true);
            }
            else
            {
                var created = await _products.CreateAsync(_session.CompanyId, input);
                id = created.Id;
            }

            Saved = await _lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, id!.Value);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save product {Name}", name);
            ShowError(ex.Message);
            SaveButton.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string Format(decimal value) => value > 0m ? value.ToString("0.##") : "";

    private static decimal ParseOrZero(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
