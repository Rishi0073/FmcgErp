using System.Windows;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Collects one required line of free text against a title and a detail message — originally
/// built for "why is this being reversed", general enough to reuse anywhere a single confirming
/// answer is needed (e.g. typing a name back to confirm a delete).
/// </summary>
public partial class ReasonDialog : Window
{
    /// <param name="fieldLabel">Defaults to "REASON" — the reversal flow's original label.</param>
    /// <param name="confirmButtonText">Defaults to "REVERSE".</param>
    /// <param name="emptyFieldError">Shown when the box is left blank.</param>
    public ReasonDialog(string title, string detail, string? fieldLabel = null,
        string? confirmButtonText = null, string? emptyFieldError = null)
    {
        InitializeComponent();

        TitleText.Text = title;
        DetailText.Text = detail;
        if (fieldLabel is not null) FieldLabelText.Text = fieldLabel;
        if (confirmButtonText is not null) ConfirmButton.Content = confirmButtonText;
        _emptyFieldError = emptyFieldError ?? "Say why this is being reversed.";

        Loaded += (_, _) => ReasonBox.Focus();
    }

    private readonly string _emptyFieldError = "";

    public string Reason { get; private set; } = "";

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var reason = ReasonBox.Text.Trim();
        if (reason.Length == 0)
        {
            ErrorText.Text = _emptyFieldError;
            ErrorText.Visibility = Visibility.Visible;
            ReasonBox.Focus();
            return;
        }

        Reason = reason;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
