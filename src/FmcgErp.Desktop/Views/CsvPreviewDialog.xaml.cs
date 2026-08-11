using System.Windows;
using FmcgErp.Core.Catalog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Shows what a CSV would do before any of it happens. A price list can touch thousands of
/// products, so the owner gets to look first rather than discover the damage afterwards.
/// </summary>
public partial class CsvPreviewDialog : Window
{
    public CsvPreviewDialog(IReadOnlyList<CsvRowPlan> plans)
    {
        InitializeComponent();

        Plans = plans;
        Rows.ItemsSource = plans;

        var newCount = plans.Count(p => p.Action == CsvAction.New);
        var updated = plans.Count(p => p.Action == CsvAction.Update);
        var skipped = plans.Count(p => p.Action == CsvAction.Skip);
        var errors = plans.Count(p => p.Action == CsvAction.Error);

        NewText.Text = newCount.ToString();
        UpdatedText.Text = updated.ToString();
        SkippedText.Text = skipped.ToString();
        ErrorsText.Text = errors.ToString();

        var willApply = newCount + updated;
        ImportButton.IsEnabled = willApply > 0;
        ImportButton.Content = willApply > 0 ? $"Import {willApply} row(s)" : "Nothing to import";

        FooterText.Text = errors > 0
            ? $"{errors} row(s) have problems and will be left out. Everything else imports normally."
            : "Rows marked Skip are left untouched.";
    }

    public IReadOnlyList<CsvRowPlan> Plans { get; }

    private void OnImportClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
