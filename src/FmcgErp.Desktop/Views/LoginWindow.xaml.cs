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

    private void OnSignedIn()
    {
        var shell = App.Services.GetRequiredService<ShellWindow>();

        // Promote the shell to the main window first, otherwise closing the login window with
        // ShutdownMode.OnMainWindowClose would take the whole application down with it.
        Application.Current.MainWindow = shell;
        shell.Show();

        _vm.SignedIn -= OnSignedIn;
        Close();
    }
}
