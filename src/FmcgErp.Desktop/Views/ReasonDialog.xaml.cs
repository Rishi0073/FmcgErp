using System.Windows;

namespace FmcgErp.Desktop.Views;

/// <summary>Collects the reason a financial entry is being reversed. The reason is required.</summary>
public partial class ReasonDialog : Window
{
    public ReasonDialog(string title, string detail)
    {
        InitializeComponent();

        TitleText.Text = title;
        DetailText.Text = detail;

        Loaded += (_, _) => ReasonBox.Focus();
    }

    public string Reason { get; private set; } = "";

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var reason = ReasonBox.Text.Trim();
        if (reason.Length == 0)
        {
            ErrorText.Text = "Say why this is being reversed.";
            ErrorText.Visibility = Visibility.Visible;
            ReasonBox.Focus();
            return;
        }

        Reason = reason;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
