using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Finance;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Sales;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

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

    // ───────────────────────── returns ─────────────────────────

    private void OnReturnAllClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReturnLineViewModel row }) row.ReturnAll();
    }

    private async void OnSaveReturnClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        if (Vm.ReturnTotal <= 0m)
        {
            MessageBox.Show(Window.GetWindow(this),
                Tr.Get("Finance_ReturnQtyErrorMsg"),
                Tr.Get("Finance_ReturnQtyErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var created = await Vm.SaveReturnAsync();
        if (created is null) return;

        // Offered rather than printed: the customer may not want a slip for two crushed packets.
        var print = MessageBox.Show(Window.GetWindow(this),
                string.Format(Tr.Get("Finance_ReturnSavedMsg"), created.ReturnNumber, created.ReturnAmount),
                Tr.Get("Finance_ReturnSavedTitle"), MessageBoxButton.YesNo, MessageBoxImage.Information);

        if (print == MessageBoxResult.Yes) await PrintCreditNoteAsync(created.Id);
    }

    private async void OnPrintCreditNoteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReturnRow row }) await PrintCreditNoteAsync(row.Id);
    }

    private async Task PrintCreditNoteAsync(long returnId)
    {
        if (Vm is null) return;

        try
        {
            var returns = App.Services.GetRequiredService<ISalesReturnService>();
            var session = App.Services.GetRequiredService<ISessionService>();
            var print = App.Services.GetRequiredService<IPrintService>();

            var stored = await returns.GetAsync(session.CompanyId, returnId);
            if (stored is null || session.Company is null) return;

            await print.PrintCreditNoteAsync(session.Company, stored);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not print credit note for return {Id}", returnId);
            MessageBox.Show(Window.GetWindow(this),
                string.Format(Tr.Get("Finance_CreditNotePrintErrMsg"), ex.Message),
                Tr.Get("Finance_CreditNotePrintErrTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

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
            string.Format(Tr.Get("Finance_ReverseVoucherTitle"), row.VoucherNumber, row.Amount),
            Tr.Get("Finance_ReverseVoucherDetail"));

        if (reason is null) return;
        await Vm.ReverseVoucherAsync(row, reason);
    }

    // ───────────────────────── receipts ─────────────────────────

    private async void OnReverseReceiptClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Button { DataContext: ReceiptRow row }) return;

        var reason = AskReason(
            string.Format(Tr.Get("Finance_ReverseReceiptTitle"), row.ReceiptNumber, row.Amount),
            string.Format(Tr.Get("Finance_ReverseReceiptDetail"), row.PartyName));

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
