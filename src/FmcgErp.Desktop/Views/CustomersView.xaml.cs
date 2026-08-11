using System.Windows;
using System.Windows.Controls;
using FmcgErp.Desktop.ViewModels;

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
