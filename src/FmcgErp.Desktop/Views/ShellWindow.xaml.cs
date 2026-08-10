using System.Windows;
using System.Windows.Input;
using FmcgErp.Desktop.ViewModels;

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
}
