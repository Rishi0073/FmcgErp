using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.ViewModels;

namespace FmcgErp.Desktop.Views;

public partial class BillHistoryView : UserControl
{
    public BillHistoryView()
    {
        InitializeComponent();

        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true && DataContext is BillHistoryViewModel vm) await vm.LoadAsync();
        };
    }

    private BillHistoryViewModel? Vm => DataContext as BillHistoryViewModel;

    private void OnDateFilterClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse<BillDateFilter>(tag, out var filter)) return;

        Vm.DateFilter = filter;

        if (filter == BillDateFilter.Custom)
        {
            Vm.CustomFrom = CustomFromPicker.SelectedDate is { } from
                ? DateOnly.FromDateTime(from) : null;
            Vm.CustomTo = CustomToPicker.SelectedDate is { } to
                ? DateOnly.FromDateTime(to) : null;
        }
    }

    private void OnCustomDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null) return;

        // Picking a date is itself the intent to filter by a custom range, even if the "Custom"
        // pill was not clicked first.
        CustomRadio.IsChecked = true;
        Vm.DateFilter = BillDateFilter.Custom;
        Vm.CustomFrom = CustomFromPicker.SelectedDate is { } from
            ? DateOnly.FromDateTime(from) : null;
        Vm.CustomTo = CustomToPicker.SelectedDate is { } to
            ? DateOnly.FromDateTime(to) : null;
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is BillHistoryRow row) OpenDetail(row);
    }

    /// <summary>Enter opens the highlighted bill — the keyboard equivalent of the View button.</summary>
    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && Vm != null)
        {
            e.Handled = true;
            Vm.ToggleShortPreview();
            return;
        }

        if (e.Key != Key.Enter) return;
        if (Grid.SelectedItem is not BillHistoryRow row) return;

        e.Handled = true;
        OpenDetail(row);
    }

    private void OnShortClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BillHistoryRow row } && Vm != null)
        {
            Vm.SelectedRow = row;
            Vm.IsShortPreviewOpen = true;
        }
    }

    private void OnViewClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BillHistoryRow row }) OpenDetail(row);
    }

    private void OpenDetail(BillHistoryRow row)
    {
        var dialog = new BillDetailDialog(row.Id) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();

        // Whatever happened inside — a reprint, an edit, a delete — the list has to reflect it.
        _ = Vm?.LoadAsync();
    }

    private async void OnShortReprintClick(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.ReprintAsync();
    }

    private void OnShortFullDetailClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedInvoice is { } invoice)
        {
            var dialog = new BillDetailDialog(invoice.Id) { Owner = Window.GetWindow(this) };
            dialog.ShowDialog();
            _ = Vm.LoadAsync();
        }
    }

    private void OnCopyShortBillClick(object sender, RoutedEventArgs e)
    {
        if (Vm != null)
        {
            var text = Vm.BuildShortSummaryText();
            if (!string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                }
                catch
                {
                    // Swallowed if clipboard is locked
                }
            }
        }
    }

    private void OnSendDayBillsClick(object sender, RoutedEventArgs e)
    {
        var initialDate = Vm?.ResolveActiveDate() ?? DateOnly.FromDateTime(DateTime.Today);
        var dialog = new SendDayBillsDialog(initialDate) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }
}
