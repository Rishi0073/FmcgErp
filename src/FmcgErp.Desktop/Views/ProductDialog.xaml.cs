using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using FmcgErp.Core.Catalog;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Serilog;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Adds or edits a product. The form is split into Basic information, Pricing, Barcodes and
/// Status so the three prices read as three distinct fields rather than one generic "Price".
///
/// Barcodes live inline as an editable list rather than a separate dialog: a product can carry
/// several, and every one of them has to be checked for a clash before anything is saved.
/// </summary>
public partial class ProductDialog : Window
{
    private readonly IProductService _products;
    private readonly IProductLookupService _lookup;
    private readonly ISessionService _session;
    private readonly int? _editingId;

    private readonly ObservableCollection<BarcodeRowVm> _barcodeRows = new();

    // This compact form deliberately has no Cost field, but an edit must not silently zero out
    // a purchase cost that was set some other way (CSV import, an earlier fuller form, etc).
    private decimal _existingPurchasePrice;

    /// <summary>Just the filename under DbPaths.ProductImagesDirectory, or null for no photo.</summary>
    private string? _imageFileName;

    /// <summary>One barcode row. <see cref="Id"/> is null until the row is actually persisted —
    /// for a brand-new product that only happens once the whole form is saved.</summary>
    private sealed class BarcodeRowVm : INotifyPropertyChanged
    {
        public int? Id { get; set; }

        private string _barcode = "";
        public string Barcode
        {
            get => _barcode;
            set { _barcode = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Barcode))); }
        }

        /// <summary>What is actually saved right now, so a bad edit can revert to it.</summary>
        public string SavedBarcode { get; set; } = "";

        public event PropertyChangedEventHandler? PropertyChanged;
    }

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

        BarcodeList.ItemsSource = _barcodeRows;
        _barcodeRows.CollectionChanged += (_, _) => UpdateIdentifierState();

        // The live tile preview mirrors exactly what Visual Quick Billing will show, so the
        // name band updates as the counter types rather than only after Save.
        NameBox.TextChanged += (_, _) =>
            PhotoPreviewName.Text = string.IsNullOrWhiteSpace(NameBox.Text) ? Tr.Get("Product_ProductName") : NameBox.Text;

        Loaded += async (_, _) =>
        {
            await LoadCategoriesAsync();
            if (_editingId is int id) await LoadProductAsync(id);
            else PrepareForNew();

            UpdateIdentifierState();
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>The saved product, ready to drop onto a bill.</summary>
    public ProductLookup? Saved { get; private set; }

    /// <summary>
    /// Seeds the barcode list with a code that scanned to nothing, so creating the product it
    /// belongs to does not mean retyping it off the packet.
    /// </summary>
    public void PrefillBarcode(string barcode)
    {
        barcode = barcode.Trim();
        if (barcode.Length == 0) return;

        Loaded += (_, _) =>
        {
            if (_barcodeRows.Any(r => r.Barcode == barcode)) return;

            _barcodeRows.Add(new BarcodeRowVm { Barcode = barcode, SavedBarcode = barcode });
            UpdateIdentifierState();
        };
    }

    /// <summary>Set when the user chose to open an existing product rather than create one.</summary>
    public int? OpenInstead { get; private set; }

    private void PrepareForNew()
    {
        TitleText.Text = Tr.Get("Product_AddTitle");
        Title = Tr.Get("Product_AddTitle");
        EditButtons.Visibility = Visibility.Collapsed;
        AddButtons.Visibility = Visibility.Visible;
        LoadPhotoPreview();
    }

    /// <summary>
    /// A barcode and an Internal Search Number are alternatives, never both — so having any
    /// barcode visibly stands the number down rather than letting the counter fill in a field
    /// that would be ignored.
    /// </summary>
    private void OnInternalNumberChanged(object sender, TextChangedEventArgs e) =>
        UpdateIdentifierState();

    private void UpdateIdentifierState()
    {
        if (InternalHint is null) return;

        var hasBarcode = _barcodeRows.Count > 0;

        InternalBox.IsEnabled = !hasBarcode;
        InternalHint.Text = hasBarcode
            ? Tr.Get("Product_InternalHintWithBarcode")
            : Tr.Get("Product_InternalHint");
    }

    private async Task LoadProductAsync(int id)
    {
        TitleText.Text = Tr.Get("Product_EditTitle");
        Title = Tr.Get("Product_EditTitle");
        EditButtons.Visibility = Visibility.Visible;
        AddButtons.Visibility = Visibility.Collapsed;

        var product = await _products.GetAsync(id);
        if (product is null) return;

        NameBox.Text = product.Name;
        NameTamilBox.Text = product.NameTamil ?? "";
        NameHindiBox.Text = product.NameHindi ?? "";
        WholesaleBox.Text = Format(product.WholesalePrice);
        RetailBox.Text = Format(product.RetailPrice);
        FeriwalaBox.Text = Format(product.FeriwalaPrice);
        InternalBox.Text = product.InternalNumber?.ToString() ?? "";
        ActiveCheck.IsChecked = product.IsActive;
        _existingPurchasePrice = product.PurchasePrice;

        _imageFileName = product.ImagePath;
        PhotoPreviewName.Text = product.Name;
        LoadPhotoPreview();

        if (product.CategoryId is int categoryId)
        {
            CategoryBox.SelectedItem = (CategoryBox.ItemsSource as IEnumerable<Category>)
                ?.FirstOrDefault(c => c.Id == categoryId);
        }

        var codes = await _products.GetBarcodesAsync(id);
        _barcodeRows.Clear();
        foreach (var code in codes)
            _barcodeRows.Add(new BarcodeRowVm { Id = code.Id, Barcode = code.Barcode, SavedBarcode = code.Barcode });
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

    // ───────────────────────── photo ─────────────────────────

    private void OnChangePhotoClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = Tr.Get("Product_ChoosePhoto"),
            Filter = "Images (*.jpg;*.jpeg;*.png;*.webp;*.bmp)|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
        };

        if (picker.ShowDialog(this) != true) return;

        try
        {
            var extension = Path.GetExtension(picker.FileName);
            var fileName = $"{Guid.NewGuid():N}{extension}";
            var destination = Path.Combine(DbPaths.ProductImagesDirectory, fileName);

            File.Copy(picker.FileName, destination, overwrite: true);

            _imageFileName = fileName;
            LoadPhotoPreview();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not copy product photo from {Path}", picker.FileName);
            MessageBox.Show(this, $"{Tr.Get("Product_PhotoError")}\n\n{ex.Message}",
                Tr.Get("Product_Photo"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRemovePhotoClick(object sender, RoutedEventArgs e)
    {
        // The file on disk is left alone — it may still be referenced if the counter cancels
        // this dialog without saving, and an orphaned image is harmless either way.
        _imageFileName = null;
        LoadPhotoPreview();
    }

    private void LoadPhotoPreview()
    {
        PhotoPreview.Source = null;
        PhotoPlaceholderText.Visibility = Visibility.Visible;
        RemovePhotoButton.Visibility = Visibility.Collapsed;

        if (_imageFileName is null) return;

        var path = Path.Combine(DbPaths.ProductImagesDirectory, _imageFileName);
        if (!File.Exists(path)) return;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();

            PhotoPreview.Source = image;
            PhotoPlaceholderText.Visibility = Visibility.Collapsed;
            RemovePhotoButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not load product photo {Path}", path);
        }
    }

    // ───────────────────────── barcodes ─────────────────────────

    private async void OnNewBarcodeKeyDown(object sender, KeyEventArgs e)
    {
        // A scanner ends its burst with Enter, so scanning simply adds the code.
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await AddBarcodeRowAsync();
    }

    private async void OnAddBarcodeRowClick(object sender, RoutedEventArgs e) =>
        await AddBarcodeRowAsync();

    private async Task AddBarcodeRowAsync()
    {
        var text = NewBarcodeBox.Text.Trim();
        if (text.Length == 0) return;

        ClearBarcodeError();

        if (_barcodeRows.Any(r => r.Barcode.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)))
        {
            ShowBarcodeError(Tr.Get("Product_BarcodeAlreadyInList"));
            return;
        }

        if (_editingId is int existingId)
        {
            // Editing an existing product: the barcode is a real fact the moment it is typed,
            // so it is written straight away rather than waiting for the whole form to save.
            try
            {
                var added = await _products.AddBarcodeAsync(_session.CompanyId, existingId, text);
                _barcodeRows.Add(new BarcodeRowVm
                {
                    Id = added.Id, Barcode = added.Barcode, SavedBarcode = added.Barcode,
                });
            }
            catch (BarcodeInUseException ex)
            {
                OfferOpenExisting(ex.Barcode, ex.ProductName, ex.ProductId);
                return;
            }
        }
        else
        {
            // No product exists yet — just check the barcode is free and hold it in memory.
            // Nothing is written until the whole form is saved.
            var owner = await _products.FindBarcodeOwnerAsync(_session.CompanyId, text);
            if (owner is { } clash)
            {
                OfferOpenExisting(text, clash.ProductName, clash.ProductId);
                return;
            }

            _barcodeRows.Add(new BarcodeRowVm { Barcode = text, SavedBarcode = text });
        }

        NewBarcodeBox.Clear();
        NewBarcodeBox.Focus();
    }

    private async void OnBarcodeRowLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: BarcodeRowVm row }) return;

        var text = row.Barcode.Trim();

        if (text.Length == 0)
        {
            // A stray click-away with the box emptied should not silently drop the barcode.
            row.Barcode = row.SavedBarcode;
            return;
        }

        if (text == row.SavedBarcode) return;

        if (_barcodeRows.Any(r => r != row && r.Barcode.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)))
        {
            ShowBarcodeError(Tr.Get("Product_BarcodeAlreadyInList"));
            row.Barcode = row.SavedBarcode;
            return;
        }

        if (row.Id is int id)
        {
            try
            {
                await _products.UpdateBarcodeAsync(_session.CompanyId, id, text);
                row.SavedBarcode = text;
            }
            catch (BarcodeInUseException ex)
            {
                ShowBarcodeError(Tr.Get("Product_BarcodeAssignedTo").Replace("{Barcode}", text).Replace("{Product}", ex.ProductName));
                row.Barcode = row.SavedBarcode;
            }
            catch (Exception ex)
            {
                ShowBarcodeError(ex.Message);
                row.Barcode = row.SavedBarcode;
            }
        }
        else
        {
            var owner = await _products.FindBarcodeOwnerAsync(_session.CompanyId, text);
            if (owner is { } clash)
            {
                ShowBarcodeError(Tr.Get("Product_BarcodeAssignedTo").Replace("{Barcode}", text).Replace("{Product}", clash.ProductName));
                row.Barcode = row.SavedBarcode;
                return;
            }

            row.SavedBarcode = text;
        }
    }

    private async void OnRemoveBarcodeRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BarcodeRowVm row }) return;

        if (row.Id is int id)
        {
            try
            {
                await _products.RemoveBarcodeAsync(id);
            }
            catch (Exception ex)
            {
                ShowBarcodeError(ex.Message);
                return;
            }
        }

        _barcodeRows.Remove(row);
    }

    /// <summary>Offers to jump to the product that already owns a clashing barcode.</summary>
    private void OfferOpenExisting(string barcode, string productName, int productId)
    {
        var open = MessageBox.Show(this,
            Tr.Get("Product_BarcodeAlreadyUsedMsg").Replace("{Product}", productName).Replace("{Barcode}", barcode),
            Tr.Get("Product_BarcodeAlreadyUsedTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

        if (open)
        {
            OpenInstead = productId;
            DialogResult = false;
        }
        else
        {
            ShowBarcodeError(Tr.Get("Product_BarcodeAssignedTo").Replace("{Barcode}", barcode).Replace("{Product}", productName));
        }
    }

    private void ShowBarcodeError(string message)
    {
        BarcodeErrorText.Text = message;
        BarcodeErrorText.Visibility = Visibility.Visible;
    }

    private void ClearBarcodeError() => BarcodeErrorText.Visibility = Visibility.Collapsed;

    // ───────────────────────── save ─────────────────────────

    private async void OnSaveCloseClick(object sender, RoutedEventArgs e) => await SaveAsync(andNew: false);

    private async void OnSaveNewClick(object sender, RoutedEventArgs e) => await SaveAsync(andNew: true);

    private async Task SaveAsync(bool andNew)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowError(Tr.Get("Product_ErrorNoName"));
            NameBox.Focus();
            return;
        }

        var retail = ParseOrZero(RetailBox.Text);
        var wholesale = ParseOrZero(WholesaleBox.Text);
        var feriwala = ParseOrZero(FeriwalaBox.Text);

        if (retail <= 0m && wholesale <= 0m && feriwala <= 0m)
        {
            ShowError(Tr.Get("Product_ErrorNoPrice"));
            RetailBox.Focus();
            return;
        }

        // Only when creating: a near-identical name usually means the product is already on
        // file under a slightly different spelling. Offered, never enforced — "Lays 50g" and
        // "Lays 50g Masala" are genuinely different items.
        if (_editingId is null && !await ConfirmNotADuplicateAsync(name)) return;

        // Everything already typed was checked as it was typed, but a second product could have
        // grabbed one of these barcodes in the meantime — so the whole batch is re-checked as
        // one unit right before the write. A clash here cancels the save outright: nothing is
        // partially created.
        if (_editingId is null)
        {
            foreach (var row in _barcodeRows)
            {
                var owner = await _products.FindBarcodeOwnerAsync(_session.CompanyId, row.Barcode);
                if (owner is { } clash)
                {
                    OfferOpenExisting(row.Barcode, clash.ProductName, clash.ProductId);
                    return;
                }
            }
        }

        var input = new NewProduct
        {
            Name = name,
            NameTamil = NameTamilBox.Text.Trim(),
            NameHindi = NameHindiBox.Text.Trim(),
            RetailPrice = retail,
            WholesalePrice = wholesale,
            FeriwalaPrice = feriwala,
            PurchasePrice = _existingPurchasePrice,
            ImagePath = _imageFileName,
            Barcode = _barcodeRows.Count > 0 ? _barcodeRows[0].Barcode : null,
            InternalNumber = ParseNumber(InternalBox.Text),
            CategoryId = (CategoryBox.SelectedItem as Category)?.Id,
        };

        SetButtonsEnabled(false);
        try
        {
            int id;

            if (_editingId is int existing)
            {
                await _products.UpdateAsync(existing, input, ActiveCheck.IsChecked == true);
                id = existing;
            }
            else
            {
                var created = await _products.CreateAsync(_session.CompanyId, input);
                id = created.Id;

                // The primary barcode travelled in with the product itself; the rest attach
                // one at a time now that there is an id to attach them to.
                var failed = new List<string>();
                for (var i = 1; i < _barcodeRows.Count; i++)
                {
                    try
                    {
                        await _products.AddBarcodeAsync(_session.CompanyId, id, _barcodeRows[i].Barcode);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not attach barcode {Barcode} to new product {Id}",
                            _barcodeRows[i].Barcode, id);
                        failed.Add(_barcodeRows[i].Barcode);
                    }
                }

                if (failed.Count > 0)
                {
                    MessageBox.Show(this,
                        Tr.Get("Product_BarcodeConflictMsg").Replace("{Name}", name).Replace("{Failed}", string.Join("\n", failed)),
                        Tr.Get("Product_BarcodeConflictTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            Saved = await _lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, id);

            if (andNew)
            {
                ResetForNextProduct();
            }
            else
            {
                DialogResult = true;
            }
        }
        catch (BarcodeInUseException ex)
        {
            // Nothing was saved — the transaction inside CreateAsync rolled back, so there is no
            // partial product sitting in the database.
            OfferOpenExisting(ex.Barcode, ex.ProductName, ex.ProductId);
        }
        catch (InternalNumberInUseException ex)
        {
            MessageBox.Show(this,
                Tr.Get("Product_InternalNumberAlreadyUsedMsg").Replace("{Number}", ex.Number.ToString()).Replace("{Product}", ex.ProductName),
                Tr.Get("Product_InternalNumberAlreadyUsedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);

            InternalBox.Focus();
            InternalBox.SelectAll();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save product {Name}", name);
            ShowError(ex.Message);
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        SaveButton.IsEnabled = enabled;
        SaveNewButton.IsEnabled = enabled;
        SaveCloseButton.IsEnabled = enabled;
    }

    /// <summary>
    /// Clears everything but Category — re-picking the same category for every item in a stack
    /// of new products would be the slowest part of entering them.
    /// </summary>
    private void ResetForNextProduct()
    {
        NameBox.Clear();
        NameTamilBox.Clear();
        NameHindiBox.Clear();
        InternalBox.Clear();
        WholesaleBox.Clear();
        RetailBox.Clear();
        FeriwalaBox.Clear();
        NewBarcodeBox.Clear();
        _barcodeRows.Clear();
        ErrorText.Visibility = Visibility.Collapsed;
        ClearBarcodeError();

        // A photo is specific to one product — it does not carry over the way Category does.
        _imageFileName = null;
        LoadPhotoPreview();

        NameBox.Focus();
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
            Tr.Get("Product_SimilarExistsMsg").Replace("{Names}", names),
            Tr.Get("Product_SimilarExistsTitle"),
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

    private void OnAITransliterateClick(object sender, RoutedEventArgs e)
    {
        var englishName = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(englishName))
        {
            ShowError(Tr.Get("Product_ErrorNoName"));
            NameBox.Focus();
            return;
        }

        if (!string.IsNullOrWhiteSpace(NameTamilBox.Text) || !string.IsNullOrWhiteSpace(NameHindiBox.Text))
        {
            var confirm = MessageBox.Show("Existing approved transliteration will be replaced. Continue?", "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var dialog = new TransliterateReviewDialog(englishName) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            NameTamilBox.Text = dialog.TamilText;
            NameHindiBox.Text = dialog.HindiText;
        }
    }

    private void OnTransliterationTextChanged(object sender, TextChangedEventArgs e)
    {
        if (AITransliterateButton == null) return;
        
        bool hasTransliteration = !string.IsNullOrWhiteSpace(NameTamilBox.Text) || !string.IsNullOrWhiteSpace(NameHindiBox.Text);
        AITransliterateButton.Content = hasTransliteration ? "Re-Transliterate" : Tr.Get("Product_AITransliterate");
    }
}
