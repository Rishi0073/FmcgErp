using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Sales;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// The counter screen, laid out the way this shop's previous till was: cart left, categories
/// down the middle, tiles right, totals and actions along the bottom.
///
/// It binds to the same <see cref="BillingViewModel"/> as before, so every rule already proven by
/// the tests — merge-on-rescan, tier pricing, held bills, Quick Sale — behaves identically. Only
/// the presentation is new.
/// </summary>
public partial class CounterView : UserControl
{
    private readonly StringBuilder _scannerBuffer = new();
    private DateTime _lastScannerKeystroke = DateTime.MinValue;
    private const int ScannerMaxIntervalMs = 65;

    public CounterView()
    {
        InitializeComponent();

        Loaded += async (_, _) =>
        {
            // The strip and the tiles are part of this screen, not a mode you switch into, so
            // they have to be populated on arrival rather than waiting for a toggle.
            if (Vm is not null)
            {
                await Vm.RefreshCategoriesAsync();
                await Vm.LoadVisualProductsAsync();
            }

            FocusInitialTarget();
        };

        PreviewTextInput += OnPreviewTextInput;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;

        var now = DateTime.UtcNow;
        if ((now - _lastScannerKeystroke).TotalMilliseconds > ScannerMaxIntervalMs)
        {
            _scannerBuffer.Clear();
        }

        _lastScannerKeystroke = now;
        _scannerBuffer.Append(e.Text);
    }

    private BillingViewModel? Vm => DataContext as BillingViewModel;

    // ───────────────────────── focus ─────────────────────────

    /// <summary>
    /// Puts the cursor where the owner asked for it in Settings, so a new bill is ready for the
    /// scanner, the search box or the customer without anyone touching the mouse.
    /// </summary>
    private void FocusInitialTarget()
    {
        var target = App.Services.GetService<IAppSettings>()?.InitialCursor
                     ?? InitialCursor.Barcode;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            switch (target)
            {
                case InitialCursor.ProductSearch:
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    break;

                case InitialCursor.Customer:
                    // The customer combo is the first focusable thing in that strip.
                    MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                    break;

                default:
                    BarcodeBox.Focus();
                    BarcodeBox.SelectAll();
                    break;
            }
        }), DispatcherPriority.Input);
    }

    /// <summary>Back to the scanner, which is where the next action almost always starts.</summary>
    private void ArmScanner()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            BarcodeBox.Clear();
            BarcodeBox.Focus();
        }), DispatcherPriority.Input);
    }

    // ───────────────────────── entry ─────────────────────────

    private async void OnBarcodeKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null || e.Key != Key.Enter) return;
        e.Handled = true;

        var code = BarcodeBox.Text.Trim();
        BarcodeBox.Clear();
        await ProcessScannedBarcodeAsync(code);
    }

    private async Task ProcessScannedBarcodeAsync(string code)
    {
        if (Vm is null) return;

        code = code.Trim();
        if (code.Length == 0) return;

        // Support multiplier shorthand like "2*89010300..."
        var quantity = ParseQuantity();
        var star = code.IndexOf('*');
        if (star > 0 && decimal.TryParse(code[..star], out var typed) && typed > 0m)
        {
            quantity = typed;
            code = code[(star + 1)..].Trim();
        }

        if (code.Length == 0) return;

        var lookup = App.Services.GetRequiredService<IProductLookupService>();
        var session = App.Services.GetRequiredService<ISessionService>();

        var product = await lookup.FindByBarcodeAsync(
            session.CompanyId, session.WarehouseId, code);

        if (product is not null)
        {
            Vm.AddProduct(product, product.QuantityPerScan * quantity, BillLineOrigin.Barcode);
            ResetQuantity();
            ArmScanner();
            return;
        }

        // Try single search match if not found by exact barcode
        var results = await lookup.SearchAsync(
            session.CompanyId, session.WarehouseId, code, 30);

        if (results.Count == 1)
        {
            Vm.AddProduct(results[0], quantity, BillLineOrigin.Barcode);
            ResetQuantity();
            ArmScanner();
            return;
        }

        // Nothing matched. Say so without a modal that would swallow the next scan.
        var choice = MessageBox.Show(
            Window.GetWindow(this),
            string.Format(Tr.Get("Billing_BarcodeNotFoundMessage"), code),
            Tr.Get("Billing_BarcodeNotFoundTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question,
            MessageBoxResult.No);

        if (choice == MessageBoxResult.Yes)
        {
            await AddProductAsync(code);
        }
        else if (choice == MessageBoxResult.No)
        {
            Vm.ScanText = code;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        ArmScanner();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                var text = SearchBox.Text.Trim();

                // Quick Sale shorthand: e.g. "300 2" -> price 300, quantity 2
                if (BillingViewModel.TryParseQuickSale(text, out var qsPrice, out var qsQty))
                {
                    Vm.AddQuickSaleDirect(qsPrice, qsQty);
                    ResetQuantity();
                    Vm.ScanText = "";
                    Vm.CloseSearchCommand.Execute(null);
                    ArmScanner();
                    return;
                }

                if (Vm.SearchResults.Count > 0)
                {
                    Vm.AddProduct(
                        Vm.SelectedSearchResult ?? Vm.SearchResults[0], ParseQuantity());
                    ResetQuantity();
                    Vm.ScanText = "";
                    Vm.CloseSearchCommand.Execute(null);
                    ArmScanner();
                }
                break;

            case Key.Down when Vm.IsSearchOpen:
                e.Handled = true;
                MoveResultSelection(1);
                break;

            case Key.Up when Vm.IsSearchOpen:
                e.Handled = true;
                MoveResultSelection(-1);
                break;

            case Key.Escape:
                e.Handled = true;
                Vm.ScanText = "";
                Vm.CloseSearchCommand.Execute(null);
                ArmScanner();
                break;
        }
    }

    private void MoveResultSelection(int delta)
    {
        if (Vm is null || Vm.SearchResults.Count == 0) return;

        var index = Vm.SelectedSearchResult is null
            ? 0
            : Vm.SearchResults.IndexOf(Vm.SelectedSearchResult) + delta;

        Vm.SelectedSearchResult = Vm.SearchResults[
            Math.Clamp(index, 0, Vm.SearchResults.Count - 1)];
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null) return;

        // The popup keeps focus in the search box, so no selection event reaches the view-model;
        // the clicked container has to be resolved by hand.
        var item = ResultsList.ContainerFromElement(e.OriginalSource as DependencyObject);
        if (item is not ListBoxItem { DataContext: ProductLookup product }) return;

        Vm.AddProduct(product, ParseQuantity());
        ResetQuantity();
        Vm.ScanText = "";
        Vm.CloseSearchCommand.Execute(null);
        ArmScanner();
    }

    private decimal ParseQuantity() =>
        decimal.TryParse(QtyBox.Text, out var q) && q > 0m ? q : 1m;

    private void ResetQuantity() => QtyBox.Text = "1";

    // ───────────────────────── cart ─────────────────────────

    private async void OnLineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;

        if (LinesGrid.SelectedItem != null)
        {
            LinesGrid.ScrollIntoView(LinesGrid.SelectedItem);
        }

        await Vm.RefreshLastSoldPriceAsync(App.Services.GetRequiredService<ISalesHistoryService>());
    }

    /// <summary>Picking a customer adopts their type, which in turn re-prices the bill — the
    /// type change below does the actual repricing; this only fetches their old dues.</summary>
    private async void OnCustomerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;
        await Vm.RefreshCustomerDuesAsync();
    }

    /// <summary>
    /// Re-prices every catalogue line already on the bill onto the newly selected type —
    /// whether the cashier changed it directly or it followed automatically from picking a
    /// customer of a different type.
    /// </summary>
    private async void OnPriceTierSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;
        await Vm.RepriceActiveTabAsync();
    }

    private void OnQuickQuantityClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { Tag: decimal amount }) return;

        Vm.BumpQuantity(amount);
        ArmScanner();
    }

    private void OnTabClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || sender is not FrameworkElement { Tag: BillTabViewModel tab }) return;

        Vm.ActiveTab = tab;
        ArmScanner();
    }

    private void OnUnholdClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var held = Vm.HeldBills.ToList();
        if (held.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), Tr.Get("Billing_NoBillsOnHold"),
                Tr.Get("Billing_UnholdTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new HeldBillsDialog(held) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Chosen is null) return;

        if (dialog.DeleteInstead) _ = Vm.DeleteHeldBillAsync(dialog.Chosen);
        else Vm.ResumeBillCommand.Execute(dialog.Chosen);

        ArmScanner();
    }

    // ───────────────────────── categories ─────────────────────────

    private async void OnNewCategoryClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var dialog = new CategoryDialog() { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var categories = App.Services.GetRequiredService<ICategoryService>();
            var session = App.Services.GetRequiredService<ISessionService>();

            await categories.CreateAsync(session.CompanyId, dialog.CategoryName);
            await Vm.RefreshCategoriesAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not create category {Name}", dialog.CategoryName);
            MessageBox.Show(Window.GetWindow(this), ex.Message,
                Tr.Get("Category_NewTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Rename, reorder or hide — never delete, because the goods in it would be orphaned.</summary>
    private async void OnCategoryRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null) return;
        if (sender is not FrameworkElement { Tag: BillingViewModel.VisualCategoryOption option }) return;
        if (option.Id is not int categoryId) return;      // "ALL" is not a real category

        e.Handled = true;

        var dialog = new CategoryDialog(option.Name) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var categories = App.Services.GetRequiredService<ICategoryService>();
            var session = App.Services.GetRequiredService<ISessionService>();

            if (dialog.HideRequested)
                await categories.SetActiveAsync(session.CompanyId, categoryId, false);
            else if (dialog.MoveDelta != 0)
                await categories.ReorderAsync(session.CompanyId, categoryId, dialog.MoveDelta);
            else
                await categories.RenameAsync(session.CompanyId, categoryId, dialog.CategoryName);

            await Vm.RefreshCategoriesAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not update category {Id}", categoryId);
            MessageBox.Show(Window.GetWindow(this), ex.Message,
                Tr.Get("Category_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ───────────────────────── tiles and products ─────────────────────────

    private void OnTileClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || sender is not FrameworkElement { Tag: ProductLookup product }) return;

        Vm.AddFromVisualTile(product);
        ArmScanner();
    }

    /// <summary>
    /// The big green tile's twin: this creates a product with no manufacturer barcode, found by
    /// its photo and its Internal Search Number. Barcoded goods go through Product Management.
    /// </summary>
    private async void OnNewProductClick(object sender, RoutedEventArgs e) =>
        await AddProductAsync(null);

    private async Task AddProductAsync(string? barcode)
    {
        if (Vm is null) return;

        var dialog = new ProductDialog(null) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Saved is not null)
        {
            Vm.AddProduct(dialog.Saved, ParseQuantity());
            ResetQuantity();
            await Vm.LoadVisualProductsAsync();
        }

        _ = barcode;
        ArmScanner();
    }

    private async void OnNewCustomerClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var dialog = new CustomerDialog(null) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.SavedId is not int id) return;

        // Reload the list and select the new customer straight onto this bill, without
        // disturbing anything already rung up.
        await Vm.LoadAsync();
        var customer = Vm.Customers.FirstOrDefault(c => c.Id == id);
        if (customer is not null && Vm.ActiveTab is not null)
        {
            Vm.ActiveTab.Customer = customer;
            await Vm.RepriceActiveTabAsync();
        }

        ArmScanner();
    }

    // ───────────────────────── payment and shortcuts ─────────────────────────

    /// <summary>
    /// Each tender button opens the payment screen with that method already filled in for the
    /// whole bill. Split opens it blank. Every figure stays editable there — the button is a
    /// head start, not a decision, and all the validation still runs.
    /// </summary>
    private async void OnTenderClick(object sender, RoutedEventArgs e)
    {
        var preset = (sender as Button)?.Tag as string;
        await TakePaymentAsync(preset);
    }

    private async Task TakePaymentAsync(string? preset = null)
    {
        if (Vm?.ActiveTab is null) return;

        if (Vm.ActiveTab.IsEmpty)
        {
            MessageBox.Show(Window.GetWindow(this),
                Tr.Get("Billing_CartEmpty"),
                Tr.Get("Payment_Title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new PaymentDialog(Vm, Vm.ActiveTab, preset)
        {
            Owner = Window.GetWindow(this),
        };

        dialog.ShowDialog();
        ArmScanner();

        await Task.CompletedTask;
    }

    private async void OnShortcutClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key }) await RunShortcutAsync(key);
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        if (e.Key == Key.PageUp || e.Key == Key.PageDown)
        {
            if (!IsEditingTextField())
            {
                e.Handled = true;
                MoveSelection(e.Key == Key.PageUp ? -1 : 1);
                return;
            }
        }

        if (e.Key == Key.Delete)
        {
            if (!IsEditingTextField() && Vm.ActiveTab?.SelectedLine != null)
            {
                e.Handled = true;
                if (MessageBox.Show(Window.GetWindow(this),
                        "Remove this item?", "Remove Item", 
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    Vm.ActiveTab.Remove(Vm.ActiveTab.SelectedLine);
                }
                return;
            }
        }

        if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            var now = DateTime.UtcNow;
            var isFastScan = _scannerBuffer.Length >= 3 &&
                             (now - _lastScannerKeystroke).TotalMilliseconds <= 180;

            if (isFastScan)
            {
                var scannedBarcode = _scannerBuffer.ToString().Trim();
                _scannerBuffer.Clear();

                e.Handled = true;

                // Clear any scanner noise from SearchBox or QtyBox
                if (SearchBox.IsFocused)
                {
                    Vm.CloseSearchCommand.Execute(null);
                    Vm.ScanText = "";
                }
                else if (QtyBox.IsFocused && QtyBox.Text.Length > 2)
                {
                    ResetQuantity();
                }

                await ProcessScannedBarcodeAsync(scannedBarcode);
                return;
            }

            _scannerBuffer.Clear();
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.N:
                    e.Handled = true;
                    Vm.NewBillCommand.Execute(null);
                    ArmScanner();
                    return;

                case Key.Q:
                    e.Handled = true;
                    EditSelectedCell(2);       // quantity
                    return;

                case Key.S:
                    e.Handled = true;
                    await Vm.CycleLinePriceTierAsync();
                    return;
            }
        }

        switch (e.Key)
        {
            case Key.F1:
            case Key.F2:
            case Key.F3:
            case Key.F4:
            case Key.F5:
            case Key.F6:
            case Key.F7:
            case Key.F8:
            case Key.F9:
            case Key.F10:
            case Key.F12:
                e.Handled = true;
                await RunShortcutAsync(e.Key.ToString());
                break;
        }
    }

    /// <summary>One place for every shortcut, so the bar and the keyboard cannot drift apart.</summary>
    private async Task RunShortcutAsync(string key)
    {
        if (Vm is null) return;

        switch (key)
        {
            case "F1":
                new ShortcutHelpDialog { Owner = Window.GetWindow(this) }.ShowDialog();
                ArmScanner();
                break;

            case "F2":
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;

            case "F3":
                await AddProductAsync(null);
                break;

            case "F4":
                OpenQuickSale();
                break;

            case "F5":
                EditSelectedCell(1);
                break;

            case "F6":
                EditSelectedCell(2);
                break;

            case "F7":
                Vm.HoldBillCommand.Execute(null);
                ArmScanner();
                break;

            case "F8":
                await TakePaymentAsync();
                break;

            case "F9":
                await App.Services.GetRequiredService<ShellViewModel>()
                    .NavigateAsync(ShellPage.BillHistory);
                break;

            case "F10":
                Vm.NewBillCommand.Execute(null);
                ArmScanner();
                break;

            case "F12":
                // Order Chat is now the Orders workspace: many orders, each saved and confirmed on its own.
                await App.Services.GetRequiredService<ShellViewModel>().NavigateAsync(ShellPage.Orders);
                break;
        }
    }

    private bool IsEditingTextField()
    {
        var focused = Keyboard.FocusedElement as FrameworkElement;
        if (focused is TextBox txt)
        {
            if (txt == BarcodeBox) return false;
            return true;
        }
        return false;
    }

    private void MoveSelection(int delta)
    {
        if (Vm?.ActiveTab == null || Vm.ActiveTab.Lines.Count == 0) return;

        var lines = Vm.ActiveTab.Lines;
        var current = Vm.ActiveTab.SelectedLine;
        int index = current != null ? lines.IndexOf(current) : -1;
        
        if (index < 0 && delta > 0) index = -1;
        if (index < 0 && delta < 0) index = lines.Count;
        
        index += delta;
        index = Math.Clamp(index, 0, lines.Count - 1);
        
        Vm.ActiveTab.SelectedLine = lines[index];
    }

    private void OpenQuickSale()
    {
        if (Vm is null) return;

        var dialog = new QuickSaleDialog() { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && Vm.ActiveTab is not null)
        {
            Vm.ActiveTab.Add(new BillLineViewModel(
                dialog.ItemName, dialog.Price, dialog.Quantity));
        }

        ArmScanner();
    }

    private void EditSelectedCell(int columnIndex)
    {
        if (Vm?.ActiveTab?.SelectedLine is null) return;

        LinesGrid.CurrentCell = new DataGridCellInfo(
            Vm.ActiveTab.SelectedLine, LinesGrid.Columns[columnIndex]);
        LinesGrid.Focus();
        LinesGrid.BeginEdit();
    }

    private async void OnPriceTierChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm != null && e.RemovedItems.Count > 0)
        {
            await Vm.RepriceActiveTabAsync();
        }
    }
}
