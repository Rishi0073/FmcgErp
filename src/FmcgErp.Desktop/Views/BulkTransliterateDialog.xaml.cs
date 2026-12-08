using System.Windows;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public partial class BulkTransliterateDialog : Window
{
    public BulkTransliterateDialog()
    {
        InitializeComponent();
        DataContext = App.Services.GetRequiredService<BulkTransliterateViewModel>();
        Loaded += async (s, e) => await Vm.LoadAsync();
    }

    private BulkTransliterateViewModel Vm => (BulkTransliterateViewModel)DataContext;

    private void OnApproveRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TransliterateRow row })
        {
            row.IsApproved = true;
            row.IsRejected = false;
        }
    }

    private void OnRejectRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TransliterateRow row })
        {
            row.IsApproved = false;
            row.IsRejected = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (Vm.IsBusy) return;
        Vm.IsBusy = true;
        try
        {
            await Vm.SaveAsync();
            DialogResult = true;
        }
        finally
        {
            Vm.IsBusy = false;
        }
    }
}
