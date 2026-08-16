using System.Windows;
using System.Windows.Input;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public partial class ShellWindow : Window
{
    private readonly ShellViewModel _vm;

    public ShellWindow(ShellViewModel vm)
    {
        InitializeComponent();

        _vm = vm;
        DataContext = vm;

        Loaded += async (_, _) => await vm.LoadAsync();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>
    /// Only the theme toggle lives here. Ctrl+N/W/Tab belong to the billing screen's tabs, and
    /// the F-keys are the counter's, so the shell deliberately stays out of their way.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.D)
        {
            e.Handled = true;
            _vm.ToggleThemeCommand.Execute(null);
        }
    }

    /// <summary>
    /// Opens a different shop by returning to the login screen — Users belong to one shop each,
    /// so there is no "switch" without signing in again as someone who actually has an account
    /// there. Never fully quits the app.
    /// </summary>
    private void OnSwitchShopClick(object sender, RoutedEventArgs e) => ReturnToLogin("switch shops");

    private void OnSignOutClick(object sender, RoutedEventArgs e) => ReturnToLogin("sign out");

    private void ReturnToLogin(string action)
    {
        if (_vm.HasUnfinishedBill)
        {
            if (MessageBox.Show(this,
                    $"There is an unfinished bill on the till. Hold it first if you want to " +
                    $"come back to it — otherwise it will be lost.\n\n{Capitalize(action)} anyway?",
                    "Unfinished bill", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var session = App.Services.GetRequiredService<ISessionService>();
        session.SignOut();

        var login = App.Services.GetRequiredService<LoginWindow>();
        Application.Current.MainWindow = login;
        login.Show();

        Close();
    }

    private static string Capitalize(string s) => char.ToUpper(s[0]) + s[1..];
}
