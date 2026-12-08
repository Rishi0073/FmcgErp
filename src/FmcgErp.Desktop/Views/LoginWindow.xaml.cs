using System.Windows;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public partial class LoginWindow : Window
{
    private readonly LoginViewModel _vm;

    public LoginWindow(LoginViewModel vm)
    {
        InitializeComponent();

        _vm = vm;
        DataContext = vm;
        vm.SignedIn += OnSignedIn;

        Loaded += async (_, _) =>
        {
            await vm.LoadAsync();
            UsernameBox.Focus();
            UsernameBox.SelectAll();
        };
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e) =>
        await _vm.SignInAsync(PasswordBox.Password);

    private async void OnNewShopClick(object sender, RoutedEventArgs e)
    {
        var dialog = new CreateShopDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;

        await _vm.LoadAsync();

        if (dialog.CreatedCompanyId is int id)
            _vm.SelectedCompany = _vm.Companies.FirstOrDefault(c => c.Id == id) ?? _vm.SelectedCompany;

        UsernameBox.Focus();
    }

    private void OnSignedIn()
    {
        // The billing screen's tabs are the one piece of session state that never re-reads
        // itself from the database, so a shop switch (or a different user signing back in)
        // has to be told explicitly to start clean.
        App.Services.GetRequiredService<BillingViewModel>().ResetForNewSession();

        var shell = App.Services.GetRequiredService<ShellWindow>();
        (shell.DataContext as ShellViewModel)!.CurrentPage = ShellPage.Billing;

        // Promote the shell to the main window first, otherwise closing the login window with
        // ShutdownMode.OnMainWindowClose would take the whole application down with it.
        Application.Current.MainWindow = shell;
        shell.Show();

        _vm.SignedIn -= OnSignedIn;
        Close();
    }
}
