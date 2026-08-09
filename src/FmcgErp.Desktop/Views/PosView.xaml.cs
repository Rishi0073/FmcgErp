using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

public partial class PosView : UserControl
{
    public PosView()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            ApplyGstVisibility();
            FocusScanBox();
        };
        PreviewKeyDown += OnViewKeyDown;

        // Whenever the billing screen becomes visible again, the caret belongs in the scan box.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) FocusScanBox();
        };
    }

    private PosViewModel? Vm => DataContext as PosViewModel;

    /// <summary>
    /// Shows or hides the tax columns for the whole session. DataGrid columns are not part of the
    /// visual tree, so their Visibility cannot be data-bound the way an ordinary element's can —
    /// it has to be set from code.
    /// </summary>
    private void ApplyGstVisibility()
    {
        var visibility = Vm?.IsGstEnabled == true ? Visibility.Visible : Visibility.Collapsed;

        GstRateColumn.Visibility = visibility;
        TaxColumn.Visibility = visibility;
    }

    private void FocusScanBox()
    {
        // Dispatch at input priority so focus lands after the layout pass completes.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ScanBox.Focus();
            ScanBox.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>
    /// Keys inside the scan box. Down/Up walk the type-ahead list without the caret leaving the
    /// box, so a cashier can scan, type, and pick entirely from the home row.
    /// </summary>
    private async void OnScanKeyDown(object sender, KeyEventArgs e)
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
                if (Vm.IsSearchOpen) Vm.CloseSearchCommand.Execute(null);
                else Vm.ScanText = "";
                break;
        }
    }

    /// <summary>
    /// Adds the product the cashier clicked in the search list.
    ///
    /// The list lives in a Popup that deliberately keeps focus in the scan box, so no selection
    /// event ever reaches the view-model on a click — without this the results could only be
    /// picked with the keyboard. Resolving the container from the click target also means clicks
    /// on the scrollbar or on empty space below the last row are ignored.
    /// </summary>
    private void OnSearchResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || e.OriginalSource is not DependencyObject source) return;

        if (ItemsControl.ContainerFromElement(ResultsList, source) is not ListBoxItem
            {
                DataContext: ProductLookup product
            })
        {
            return;
        }

        e.Handled = true;
        Vm.SelectedSearchResult = product;
        Vm.AddSelectedSearchResultCommand.Execute(null);
    }

    private void MoveResultSelection(int delta)
    {
        if (Vm is null || Vm.SearchResults.Count == 0) return;

        var index = Vm.SelectedSearchResult is null
            ? -1
            : Vm.SearchResults.IndexOf(Vm.SelectedSearchResult);

        index = Math.Clamp(index + delta, 0, Vm.SearchResults.Count - 1);
        Vm.SelectedSearchResult = Vm.SearchResults[index];
        ResultsList.ScrollIntoView(Vm.SelectedSearchResult);
    }

    private async void OnViewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.N)
        {
            e.Handled = true;
            Vm.ClearBillCommand.Execute(null);
            FocusScanBox();
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                e.Handled = true;
                FocusScanBox();
                break;

            case Key.F9:
                e.Handled = true;
                await CheckoutCashAsync();
                break;

            case Key.F10:
                e.Handled = true;
                await OpenPaymentAsync();
                break;

            case Key.Delete when CanDeleteLine():
                e.Handled = true;
                Vm.RemoveSelectedLineCommand.Execute(null);
                break;
        }
    }

    /// <summary>
    /// Delete removes a bill line only when the grid genuinely has focus and no cell is being
    /// edited — otherwise it would eat the keystroke while the cashier is fixing a quantity.
    /// </summary>
    private bool CanDeleteLine()
    {
        if (Vm?.SelectedLine is null) return false;
        if (Keyboard.FocusedElement is TextBox) return false;

        return LinesGrid.IsKeyboardFocusWithin;
    }

    private async void OnCashCheckoutClick(object sender, RoutedEventArgs e) =>
        await CheckoutCashAsync();

    private async void OnPaymentClick(object sender, RoutedEventArgs e) => await OpenPaymentAsync();

    private async Task CheckoutCashAsync()
    {
        if (Vm is null || Vm.Lines.Count == 0) return;

        // Commit any half-typed cell before the totals are read.
        LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);

        var payments = new[]
        {
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = Vm.GrandTotal },
        };

        await Vm.CheckoutAsync(payments, print: true);
        FocusScanBox();
    }

    private async Task OpenPaymentAsync()
    {
        if (Vm is null || Vm.Lines.Count == 0) return;

        LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);

        var dialog = new PaymentDialog(Vm.GrandTotal, Vm.Customer is not null)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true)
            await Vm.CheckoutAsync(dialog.Payments, dialog.PrintReceipt);

        FocusScanBox();
    }
}
