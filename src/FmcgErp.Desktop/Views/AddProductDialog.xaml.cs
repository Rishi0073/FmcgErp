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
/// Creates a product without leaving the till. Two fields are required; everything else lives
/// behind "More details" so the common case stays a name, a price and Enter.
/// </summary>
public partial class AddProductDialog : Window
{
    private readonly IProductService _products;
    private readonly IProductLookupService _lookup;
    private readonly ISessionService _session;

    public AddProductDialog()
    {
        InitializeComponent();

        _products = App.Services.GetRequiredService<IProductService>();
        _lookup = App.Services.GetRequiredService<IProductLookupService>();
        _session = App.Services.GetRequiredService<ISessionService>();

        Loaded += async (_, _) =>
        {
            NameBox.Focus();
            await LoadCategoriesAsync();
        };
    }

    /// <summary>The saved product, ready to drop straight onto the bill.</summary>
    public ProductLookup? Created { get; private set; }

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
            // A missing category list must not stop a product being created.
            Log.Warning(ex, "Could not load categories for the add-product dialog");
        }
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

        if (!decimal.TryParse(PriceBox.Text, out var price) || price <= 0m)
        {
            ShowError("Enter a selling price.");
            PriceBox.Focus();
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            var input = new NewProduct
            {
                Name = name,
                RetailPrice = price,
                WholesalePrice = ParseOrZero(WholesaleBox.Text),
                FeriwalaPrice = ParseOrZero(FeriwalaBox.Text),
                PurchasePrice = ParseOrZero(CostBox.Text),
                OpeningStock = ParseOrZero(StockBox.Text),
                Barcode = BarcodeBox.Text,
                CategoryId = (CategoryBox.SelectedItem as Category)?.Id,
                IsWeighed = WeighedCheck.IsChecked == true,
            };

            var product = await _products.CreateAsync(_session.CompanyId, input);

            Created = await _lookup.GetByIdAsync(
                _session.CompanyId, _session.WarehouseId, product.Id);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not create product {Name}", name);
            ShowError(ex.Message);
            SaveButton.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static decimal ParseOrZero(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
