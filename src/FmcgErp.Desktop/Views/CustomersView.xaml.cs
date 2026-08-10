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
