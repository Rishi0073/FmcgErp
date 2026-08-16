using System.Windows;
using System.Windows.Controls;
using FmcgErp.Desktop.ViewModels;

namespace FmcgErp.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) (DataContext as SettingsViewModel)?.Load();
        };
    }

    private void OnManageShopsClick(object sender, RoutedEventArgs e)
    {
        new ManageShopsDialog { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void OnBackupRestoreClick(object sender, RoutedEventArgs e)
    {
        new BackupRestoreDialog { Owner = Window.GetWindow(this) }.ShowDialog();
    }
}
