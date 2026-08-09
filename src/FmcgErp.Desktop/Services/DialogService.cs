using System.Windows;

namespace FmcgErp.Desktop.Services;

public interface IDialogService
{
    void Info(string message, string title = "FMCG ERP");
    void Warn(string message, string title = "FMCG ERP");
    void Error(string message, string title = "FMCG ERP");
    bool Confirm(string message, string title = "Please confirm");
}

public class DialogService : IDialogService
{
    public void Info(string message, string title = "FMCG ERP") =>
        Show(message, title, MessageBoxImage.Information);

    public void Warn(string message, string title = "FMCG ERP") =>
        Show(message, title, MessageBoxImage.Warning);

    public void Error(string message, string title = "FMCG ERP") =>
        Show(message, title, MessageBoxImage.Error);

    public bool Confirm(string message, string title = "Please confirm") =>
        MessageBox.Show(Owner(), message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
        == MessageBoxResult.Yes;

    private static void Show(string message, string title, MessageBoxImage icon) =>
        MessageBox.Show(Owner(), message, title, MessageBoxButton.OK, icon);

    private static Window Owner() =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? Application.Current.MainWindow;
}
