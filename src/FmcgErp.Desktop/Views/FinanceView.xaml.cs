using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Finance;
using FmcgErp.Core.Ledger;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

public partial class FinanceView : UserControl
{
    public FinanceView()
    {
        InitializeComponent();

        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true && DataContext is FinanceViewModel vm) await vm.LoadAsync();
        };
    }

    private FinanceViewModel? Vm => DataContext as FinanceViewModel;

    // ───────────────────────── vouchers ─────────────────────────

    private async void OnAddIncomeClick(object sender, RoutedEventArgs e) =>
        await AddVoucherAsync(VoucherKind.Income);

    private async void OnAddExpenseClick(object sender, RoutedEventArgs e) =>
        await AddVoucherAsync(VoucherKind.Expense);

    private async Task AddVoucherAsync(VoucherKind kind)
    {
        if (Vm is null) return;

        var categories = kind == VoucherKind.Income ? Vm.IncomeCategories : Vm.ExpenseCategories;

        var dialog = new VoucherDialog(kind, categories) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Entry is null) return;

        await Vm.AddVoucherAsync(dialog.Entry);
    }

    private async void OnReverseVoucherClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: VoucherRow row }) return;

        var reason = AskReason(
            $"Reverse {row.VoucherNumber} for {row.Amount:N2}?",
            "The voucher stays on the record and stops counting towards the totals.");

        if (reason is null) return;
        await Vm.ReverseVoucherAsync(row, reason);
    }

    // ───────────────────────── receipts ─────────────────────────

    private async void OnReverseReceiptClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: ReceiptRow row }) return;

        var reason = AskReason(
            $"Reverse {row.ReceiptNumber} for {row.Amount:N2}?",
            $"{row.PartyName} will owe this money again. The receipt stays on the record.");

        if (reason is null) return;
        await Vm.ReverseReceiptAsync(row, reason);
    }

    /// <summary>
    /// Asks why, and returns null if the user backs out. A reversal without a stated reason is
    /// exactly the kind of entry nobody can explain three months later.
    /// </summary>
    private string? AskReason(string title, string detail)
    {
        var dialog = new ReasonDialog(title, detail) { Owner = Window.GetWindow(this) };
        return dialog.ShowDialog() == true ? dialog.Reason : null;
    }
}
