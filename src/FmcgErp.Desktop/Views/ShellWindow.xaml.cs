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
    /// Global navigation keys. They are handled at preview level so they work no matter which
    /// control has focus, but F-keys the billing screen owns are left for it to handle.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (!ctrl) return;

        switch (e.Key)
        {
            case Key.D1:
                _vm.NavigateCommand.Execute(ShellPage.Pos);
                e.Handled = true;
                break;
            case Key.D2:
                _vm.NavigateCommand.Execute(ShellPage.Products);
                e.Handled = true;
                break;
            case Key.D3:
                _vm.NavigateCommand.Execute(ShellPage.Dashboard);
                e.Handled = true;
                break;
            case Key.D:
                _vm.ToggleThemeCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
