using System.Windows;
using FmcgErp.Desktop.Localization;
using System.Windows.Controls;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Sales;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

public partial class CustomersView : UserControl
{
    public CustomersView()
    {
        InitializeComponent();

        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true && DataContext is CustomersViewModel vm) await vm.LoadAsync();
        };
    }

    private async void OnAddCustomerClick(object sender, RoutedEventArgs e) =>
        await OpenCustomerAsync(null);

    private async void OnEditCustomerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is CustomersViewModel { SelectedParty: not null } vm)
            await OpenCustomerAsync(vm.SelectedParty.Id);
    }

    private async Task OpenCustomerAsync(int? partyId)
    {
        if (DataContext is not CustomersViewModel vm) return;

        var dialog = new CustomerDialog(partyId) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        await vm.LoadAsync();

        // Land on whoever was just saved, so the ledger on the right matches the edit.
        if (dialog.SavedId is int id)
            vm.SelectedParty = vm.Parties.FirstOrDefault(p => p.Id == id) ?? vm.SelectedParty;
    }

    /// <summary>
    /// Rebuilds a past order onto a new bill at today's prices and jumps to the till. The
    /// original bill is only read.
    /// </summary>
    private async void OnRepeatBillClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LedgerEntry entry } ) return;
        if (entry.InvoiceId is not long invoiceId) return;
        if (DataContext is not CustomersViewModel vm || vm.SelectedParty is null) return;

        try
        {
            var shell = App.Services.GetRequiredService<ShellViewModel>();
            var history = App.Services.GetRequiredService<ISalesHistoryService>();
            var ledger = App.Services.GetRequiredService<ICustomerLedgerService>();

            var party = await ledger.GetPartyAsync(vm.CompanyId, vm.SelectedParty.Id);

            await shell.Billing.RepeatBillAsync(history, invoiceId, party);
            await shell.NavigateAsync(ShellPage.Billing);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not repeat invoice {Id}", invoiceId);
            MessageBox.Show(Window.GetWindow(this),
                $"{Tr.Get("Customers_RepeatErrorText")}\n\n{ex.Message}",
                Tr.Get("Customers_RepeatErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnReprintBillClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LedgerEntry entry }) return;
        if (entry.InvoiceId is not long invoiceId) return;

        var shell = App.Services.GetRequiredService<ShellViewModel>();
        await shell.Billing.PrintAsync(invoiceId, null);
    }

    private async void OnRecordPaymentClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CustomersViewModel vm || vm.SelectedParty is null) return;

        var dialog = new RecordPaymentDialog(vm.SelectedName, vm.SelectedOutstanding)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() != true) return;

        await vm.RecordPaymentAsync(
            dialog.Amount, dialog.Mode, dialog.Reference, dialog.Notes);
    }
}
