using System.Windows;
using System.Windows.Controls;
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

        // Barcodes are managed per product, which needs an id — so the section only appears
        // once the product exists.
        BarcodeCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// A barcode and an internal number are alternatives, never both — so typing one visibly
    /// stands the other down rather than letting the user fill in a field that gets ignored.
    /// </summary>
    private void OnInternalNumberChanged(object sender, TextChangedEventArgs e) =>
        UpdateIdentifierState();

    private void OnBarcodeChanged(object sender, TextChangedEventArgs e) =>
        UpdateIdentifierState();

    private void UpdateIdentifierState()
    {
        if (InternalHint is null) return;

        var hasBarcode = BarcodeBox.Text.Trim().Length > 0;

        InternalBox.IsEnabled = !hasBarcode || _editingId is not null;
        InternalHint.Text = hasBarcode
            ? "This product is found by its barcode, so it needs no Internal Search Number."
            : "No barcode: give it a short number (1, 2, 3…) to type at the till, or leave blank for the lowest free one.";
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
        InternalBox.Text = product.InternalNumber?.ToString() ?? "";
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

        BarcodeBox.Text = codes.FirstOrDefault()?.Barcode ?? "";
        BarcodeBox.IsReadOnly = codes.Count > 0;

        BarcodeSummary.Text = codes.Count switch
        {
            0 => "No barcodes. This product is found by its Internal Search Number.",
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
            InternalNumber = ParseNumber(InternalBox.Text),
            CategoryId = (CategoryBox.SelectedItem as Category)?.Id,
        };

        // Only when creating: a near-identical name usually means the product is already on
        // file under a slightly different spelling. Offered, never enforced — "Lays 50g" and
        // "Lays 50g Masala" are genuinely different items.
        if (_editingId is null && !await ConfirmNotADuplicateAsync(name)) return;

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
        catch (BarcodeInUseException ex)
        {
            // Nothing was saved — the transaction inside CreateAsync/AddBarcodeAsync rolled
            // back, so there is no partial product sitting in the database.
            var openExisting = MessageBox.Show(this,
                $"⚠ Barcode already used\n\n" +
                $"This barcode is already assigned to:\n{ex.ProductName}\n\nBarcode: {ex.Barcode}",
                "Barcode already used", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;

            SaveButton.IsEnabled = true;

            if (openExisting)
            {
                OpenInstead = ex.ProductId;
                DialogResult = false;
            }
        }
        catch (InternalNumberInUseException ex)
        {
            MessageBox.Show(this,
                $"⚠ Internal Search Number already used\n\n" +
                $"Number {ex.Number} is already assigned to:\n{ex.ProductName}\n\n" +
                "Choose a different number, or leave it blank for the next free one.",
                "Number already used", MessageBoxButton.OK, MessageBoxImage.Warning);

            SaveButton.IsEnabled = true;
            InternalBox.Focus();
            InternalBox.SelectAll();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save product {Name}", name);
            ShowError(ex.Message);
            SaveButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Returns false when the user would rather open the product that already exists.
    /// </summary>
    private async Task<bool> ConfirmNotADuplicateAsync(string name)
    {
        IReadOnlyList<Product> similar;
        try
        {
            similar = await _products.FindSimilarAsync(_session.CompanyId, name);
        }
        catch (Exception ex)
        {
            // A failed duplicate check must never stop a product being created.
            Log.Warning(ex, "Duplicate check failed for {Name}", name);
            return true;
        }

        if (similar.Count == 0) return true;

        var names = string.Join("\n", similar.Select(p =>
            p.InternalNumber is int n ? $"  • {p.Name}  (no. {n})" : $"  • {p.Name}"));

        var answer = MessageBox.Show(
            this,
            $"A similar product already exists:\n\n{names}\n\n" +
            "Open the existing product instead?\n\n" +
            "Yes — open it.\n" +
            "No — carry on and create this as a new product.",
            "Similar product found",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            OpenInstead = similar[0].Id;
            DialogResult = false;
            return false;
        }

        return answer == MessageBoxResult.No;
    }

    /// <summary>Set when the user chose to open an existing product rather than create one.</summary>
    public int? OpenInstead { get; private set; }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string Format(decimal value) => value > 0m ? value.ToString("0.##") : "";

    private static decimal ParseOrZero(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;

    private static int? ParseNumber(string? text) =>
        int.TryParse(text?.Trim(), out var value) && value > 0 ? value : null;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
