using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Sales;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public partial class BillingView : UserControl
{
    public BillingView()
    {
        InitializeComponent();

        Loaded += (_, _) => FocusInitialTarget();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewTextInput += OnPreviewTextInput;

        // Coming back from another screen, the caret returns to wherever bills are meant to start.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) FocusInitialTarget();
        };
    }

    private BillingViewModel? Vm => DataContext as BillingViewModel;

    private void FocusSearch() =>
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }), DispatcherPriority.Input);

    /// <summary>
    /// Puts the cursor where the owner asked for it on a fresh bill, so the first scan or
    /// keystroke needs no mouse click. Barcode and Product search are the same box — the shop
    /// simply thinks of it differently — so only Customer changes where focus lands.
    /// </summary>
    private void FocusInitialTarget()
    {
        var target = App.Services.GetRequiredService<IAppSettings>().InitialCursor;

        if (target == InitialCursor.Customer)
        {
            Dispatcher.BeginInvoke(new Action(() => CustomerBox.Focus()), DispatcherPriority.Input);
            return;
        }

        FocusSearch();
    }

    // ───────────────────────── customers ─────────────────────────

    /// <summary>
    /// Registers a customer mid-bill. The bill is untouched throughout: nothing here reloads the
    /// screen or clears a line already rung up.
    /// </summary>
    private async void OnAddCustomerClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var dialog = new QuickCustomerDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Customer is null) return;

        // Reload the list so the new name is selectable, then put them on this bill.
        await Vm.LoadAsync();

        var customer = Vm.Customers.FirstOrDefault(c => c.Id == dialog.Customer.Id);
        if (customer is null || Vm.ActiveTab is null) return;

        Vm.ActiveTab.Customer = customer;
        await Vm.RepriceActiveTabAsync();

        FocusSearch();
    }

    // ───────────────────────── history ─────────────────────────

    private async void OnCustomerHistoryClick(object sender, RoutedEventArgs e) =>
        await ShowCustomerHistoryAsync();

    /// <summary>
    /// What this customer has bought before. Opens over the bill and changes nothing on it —
    /// the cashier decides for themselves whether an old rate is still the right one.
    /// </summary>
    private async Task ShowCustomerHistoryAsync()
    {
        if (Vm?.ActiveTab?.Customer is not { } customer) return;

        var history = App.Services.GetRequiredService<ISalesHistoryService>();
        var purchases = await history.GetCustomerPurchasesAsync(
            Vm.CompanyId, customer.Id);

        HistoryDialog.ForCustomer(customer.Name, purchases)
            .ShowDialogOver(Window.GetWindow(this));

        FocusSearch();
    }

    private async void OnPriceHistoryClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.ActiveTab?.SelectedLine?.ProductId is not int productId) return;

        var history = App.Services.GetRequiredService<ISalesHistoryService>();
        var lookup = App.Services.GetRequiredService<IProductLookupService>();

        var product = await lookup.GetByIdAsync(Vm.CompanyId, Vm.WarehouseId, productId);
        if (product is null) return;

        var entries = await history.GetPriceHistoryAsync(Vm.CompanyId, productId);

        HistoryDialog.ForProduct(product, entries)
            .ShowDialogOver(Window.GetWindow(this));

        FocusSearch();
    }

    // ───────────────────────── held bills ─────────────────────────

    /// <summary>
    /// Discards a parked bill. Always confirmed: the cashier is throwing away an order somebody
    /// already spent time ringing up.
    /// </summary>
    private async void OnDeleteHeldClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: BillTabViewModel tab }) return;

        e.Handled = true;

        var answer = MessageBox.Show(Window.GetWindow(this),
            $"Delete the held bill for {tab.CustomerLabel}?\n\n" +
            $"{tab.ItemCount} item(s), {tab.Total:N2}. This cannot be undone.",
            "Delete held bill", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        await Vm.DeleteHeldBillAsync(tab);
        FocusSearch();
    }

    // ───────────────────────── unknown barcode ─────────────────────────

    private async void OnUnknownAddProductClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var code = Vm.UnknownScanCode;
        Vm.DismissUnknownScanCommand.Execute(null);

        await AddProductAsync(code);
    }

    private void OnUnknownSearchClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        // Drop the code back into the box so the cashier can edit it into a name.
        Vm.ScanText = Vm.UnknownScanCode ?? "";
        Vm.DismissUnknownScanCommand.Execute(null);

        FocusSearch();
    }

    /// <summary>
    /// Sends stray typing to the search box.
    ///
    /// A USB scanner is just a fast keyboard, and it fires wherever focus happens to be. Without
    /// this, a scan made while focus sat on a button or the grid would be silently swallowed —
    /// or worse, activate whatever had focus. Anything typed outside a real text field is
    /// therefore redirected here, which also means the cashier can simply start typing.
    /// </summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;

        // Already typing into a field — leave it alone.
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return;

        SearchBox.Focus();
        SearchBox.Text += e.Text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        e.Handled = true;
    }

    // ───────────────────────── search ─────────────────────────

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (Vm.IsSearchOpen && Vm.SelectedSearchResult is not null)
                    Vm.AddSelectedSearchResultCommand.Execute(null);
                else
                    await Vm.SubmitScanCommand.ExecuteAsync(null);
                break;

            // Down/Up walk the results without the caret leaving the box, so the whole
            // search-and-pick runs from the home row.
            case Key.Down when Vm.IsSearchOpen:
                e.Handled = true;
                MoveSelection(1);
                break;

            case Key.Up when Vm.IsSearchOpen:
                e.Handled = true;
                MoveSelection(-1);
                break;

            case Key.Escape:
                e.Handled = true;
                if (Vm.IsSearchOpen) Vm.CloseSearchCommand.Execute(null);
                else Vm.ScanText = "";
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        if (Vm is null || Vm.SearchResults.Count == 0) return;

        var index = Vm.SelectedSearchResult is null
            ? -1
            : Vm.SearchResults.IndexOf(Vm.SelectedSearchResult);

        index = Math.Clamp(index + delta, 0, Vm.SearchResults.Count - 1);
        Vm.SelectedSearchResult = Vm.SearchResults[index];
        ResultsList.ScrollIntoView(Vm.SelectedSearchResult);
    }

    /// <summary>
    /// Adds the clicked result. The popup keeps focus in the search box by design, so no
    /// selection event reaches the view-model on a click — this supplies it. Resolving the row
    /// container means clicks on the scrollbar or padding are ignored.
    /// </summary>
    private void OnSearchResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || e.OriginalSource is not DependencyObject source) return;

        if (ItemsControl.ContainerFromElement(ResultsList, source)
            is not ListBoxItem { DataContext: ProductLookup product })
        {
            return;
        }

        e.Handled = true;
        Vm.SelectedSearchResult = product;
        Vm.AddSelectedSearchResultCommand.Execute(null);
        FocusSearch();
    }

    // ───────────────────────── tabs ─────────────────────────

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not ToggleButton { DataContext: BillTabViewModel tab }) return;

        Vm.ActiveTab = tab;
        FocusSearch();
    }

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: BillTabViewModel tab }) return;

        // Stop the click bubbling to the tab underneath, which would select what we just closed.
        e.Handled = true;
        Vm.CloseBillCommand.Execute(tab);
        FocusSearch();
    }

    // ───────────────────────── quick sale ─────────────────────────

    private void OnQuickSaleKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Vm.AddQuickSaleCommand.Execute(null);
            FocusSearch();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Vm.CloseQuickSaleCommand.Execute(null);
            FocusSearch();
        }
    }

    private void OpenQuickSale()
    {
        if (Vm is null) return;

        Vm.OpenQuickSaleCommand.Execute(null);

        // Price is the first thing worth typing; the name is optional.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            QuickPrice.Focus();
            QuickPrice.SelectAll();
        }), DispatcherPriority.Input);
    }

    /// <summary>Fills the Qty field without submitting — typing a number and Enter is just as fast.</summary>
    private void OnQuickSaleQuantityShortcutClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { Tag: decimal amount }) return;

        Vm.QuickSaleQuantity = amount.ToString("0.##");
        QuickQuantity.Focus();
        QuickQuantity.SelectAll();
    }

    private void OnResumeHeldClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: BillTabViewModel tab }) return;

        Vm.ResumeBillCommand.Execute(tab);
        FocusSearch();
    }

    /// <summary>Picking a line refreshes what this customer last paid for it.</summary>
    private async void OnLineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;

        await Vm.RefreshLastSoldPriceAsync(App.Services.GetRequiredService<ISalesHistoryService>());
    }

    private void OnQuickQuantityClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { Tag: decimal amount }) return;

        Vm.BumpQuantity(amount);
        FocusSearch();
    }

    private async void OnUpdateDefaultPriceClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        await Vm.UpdateDefaultPriceAsync(App.Services.GetRequiredService<IProductService>());
        FocusSearch();
    }

    // ───────────────────────── products ─────────────────────────

    private async void OnAddProductClick(object sender, RoutedEventArgs e) =>
        await AddProductAsync();

    /// <param name="barcode">
    /// A code that scanned to nothing, pre-filled so the cashier does not retype it.
    /// </param>
    private async Task AddProductAsync(string? barcode = null)
    {
        if (Vm is null) return;

        var dialog = new ProductDialog { Owner = Window.GetWindow(this) };
        if (barcode is { Length: > 0 }) dialog.PrefillBarcode(barcode);

        if (dialog.ShowDialog() != true || dialog.Saved is null) return;

        // Straight onto the bill: the point of adding it here was to sell it now.
        Vm.AddProduct(dialog.Saved, 1m);
        FocusSearch();
    }

    /// <summary>
    /// Picking a customer adopts their type, which in turn re-prices the bill. Selecting the
    /// customer sets the type, and the type change below does the actual repricing.
    /// </summary>
    private async void OnCustomerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;

        // The tier change that follows handles repricing; this only fetches their old dues.
        await Vm.RefreshCustomerDuesAsync();
    }

    /// <summary>Re-prices every catalogue line onto the newly selected type.</summary>
    private async void OnPriceTierChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;

        await Vm.RepriceActiveTabAsync();
    }

    // ───────────────────────── payment ─────────────────────────

    private async void OnPaymentClick(object sender, RoutedEventArgs e) => await TakePaymentAsync();

    private async Task TakePaymentAsync()
    {
        if (Vm?.ActiveTab is null || Vm.ActiveTab.IsEmpty) return;

        // Commit a half-typed cell before the total is read.
        LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);

        var dialog = new PaymentDialog(Vm, Vm.ActiveTab) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();

        FocusSearch();
    }

    // ───────────────────────── keyboard ─────────────────────────

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.N:
                    e.Handled = true;
                    Vm.NewBillCommand.Execute(null);
                    FocusSearch();
                    return;

                case Key.W:
                    e.Handled = true;
                    Vm.CloseBillCommand.Execute(null);
                    FocusSearch();
                    return;

                case Key.Tab:
                    e.Handled = true;
                    if (shift) Vm.PreviousBillCommand.Execute(null);
                    else Vm.NextBillCommand.Execute(null);
                    FocusSearch();
                    return;

                // Ctrl+S cycles the selected line through the product's three bands. Not a save
                // shortcut here: this application saves a bill through payment, never Ctrl+S.
                case Key.S:
                    e.Handled = true;
                    await Vm.CycleLinePriceTierCommand.ExecuteAsync(null);
                    return;

                case Key.Q:
                    e.Handled = true;
                    EditSelectedCell(2);          // straight into the quantity cell
                    return;

                case Key.H:
                    e.Handled = true;
                    await ShowCustomerHistoryAsync();
                    return;
            }
        }

        // F-keys are safe to claim even while a text box has focus: they produce no characters,
        // so nothing the cashier is typing is disturbed.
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
            case Key.F11:
                e.Handled = true;
                await RunShortcutAsync(e.Key.ToString());
                break;

            case Key.Delete when CanDeleteLine():
                e.Handled = true;
                Vm.RemoveLineCommand.Execute(null);
                break;
        }
    }

    private async void OnShortcutClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key }) await RunShortcutAsync(key);
    }

    /// <summary>One place for every shortcut, so the bar and the keyboard cannot drift apart.</summary>
    private async Task RunShortcutAsync(string key)
    {
        if (Vm is null) return;

        switch (key)
        {
            case "F1":
                ShowHelp();
                break;

            case "F2":
                FocusSearch();
                break;

            case "F3":
                await AddProductAsync();
                break;

            case "F4":
                OpenQuickSale();
                break;

            // F5 and F6 drop straight into the price / quantity cell of the selected line.
            case "F5":
                EditSelectedCell(1);
                break;

            case "F6":
                EditSelectedCell(2);
                break;

            case "F7":
                Vm.HoldBillCommand.Execute(null);
                FocusSearch();
                break;

            case "F8":
                await TakePaymentAsync();
                break;

            case "F9":
                await TakePaymentAsync();
                break;

            case "F10":
                Vm.NewBillCommand.Execute(null);
                FocusSearch();
                break;

            case "F11":
                Vm.ToggleVisualModeCommand.Execute(null);
                break;
        }
    }

    // ───────────────────────── visual quick billing ─────────────────────────

    private void OnVisualFilterClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { Tag: string filter }) return;
        Vm.VisualFilter = filter;
    }

    private void OnVisualCategoryClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (sender is not Button { Tag: BillingViewModel.VisualCategoryOption category }) return;

        Vm.SelectedVisualCategory = category;
    }

    /// <summary>Click adds it; click again bumps the quantity — the same merge-by-product-and-price
    /// behaviour as scanning the same barcode twice.</summary>
    private void OnVisualTileClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null) return;
        if (sender is not FrameworkElement { Tag: ProductLookup product }) return;

        Vm.AddFromVisualTile(product);
    }

    private async void OnToggleFavoriteClick(object sender, RoutedEventArgs e)
    {
        // The star sits on top of the tile's click handler; stop the click from also adding the
        // product to the bill.
        e.Handled = true;

        if (Vm is null || sender is not Button { Tag: ProductLookup product }) return;
        await Vm.ToggleFavoriteAsync(product.Id);
    }

    private void ShowHelp()
    {
        new ShortcutHelpDialog { Owner = Window.GetWindow(this) }.ShowDialog();
        FocusSearch();
    }

    private void EditSelectedCell(int columnIndex)
    {
        if (Vm?.ActiveTab?.SelectedLine is null) return;

        LinesGrid.CurrentCell = new DataGridCellInfo(
            Vm.ActiveTab.SelectedLine, LinesGrid.Columns[columnIndex]);
        LinesGrid.Focus();
        LinesGrid.BeginEdit();
    }

    /// <summary>
    /// Delete removes a line only when the grid really has focus and no cell is mid-edit —
    /// otherwise it would swallow the keystroke while a quantity is being corrected.
    /// </summary>
    private bool CanDeleteLine()
    {
        if (Vm?.ActiveTab?.SelectedLine is null) return false;
        if (Keyboard.FocusedElement is TextBox) return false;

        return LinesGrid.IsKeyboardFocusWithin;
    }
}
