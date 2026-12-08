using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Shows a dynamic, amount-baked UPI QR for the exact figure the cashier entered — never a
/// static shop QR the customer would have to type an amount into by hand.
///
/// Nothing here confirms the payment actually arrived: this app has no bank connection to check
/// against, so "Payment Received" is the cashier's own word, not an automatic verification. That
/// is also why the amount can never be edited from this screen — it is fixed to what was already
/// agreed on the payment screen.
/// </summary>
public partial class UpiQrDialog : Window
{
    private readonly Company? _company;
    private readonly UpiQrDetails? _qr;

    public UpiQrDialog(decimal amount, string? note = null)
    {
        InitializeComponent();

        var settings = App.Services.GetRequiredService<IAppSettings>();
        var session = App.Services.GetRequiredService<ISessionService>();
        var qr = App.Services.GetRequiredService<IUpiQrService>();

        var upiId = settings.UpiId?.Trim();
        if (string.IsNullOrWhiteSpace(upiId))
        {
            MessageBox.Show(this,
                "No UPI ID is set up yet.\n\nGo to Settings → Payments — UPI and enter the shop's UPI ID first.",
                "UPI not configured", MessageBoxButton.OK, MessageBoxImage.Information);

            // Nothing to show — close as soon as the window is actually open.
            Loaded += (_, _) => Close();
            return;
        }

        var businessName = string.IsNullOrWhiteSpace(settings.UpiBusinessName)
            ? session.Company?.Name ?? "Shop"
            : settings.UpiBusinessName!;

        AmountText.Text = amount.ToString("₹#,##0.00");
        UpiIdText.Text = upiId;

        _company = session.Company;
        _qr = new UpiQrDetails(upiId, businessName, amount, note);

        var link = qr.BuildPaymentLink(upiId, businessName, amount, note);
        var png = qr.BuildQrPng(link);

        var image = new BitmapImage();
        using (var stream = new MemoryStream(png))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
        }
        image.Freeze();
        QrImage.Source = image;

        Loaded += (_, _) => ReferenceBox.Focus();
    }

    /// <summary>Whatever the cashier typed as the UTR/transaction number — optional.</summary>
    public string? ReferenceNumber { get; private set; }

    private void OnReceivedClick(object sender, RoutedEventArgs e)
    {
        var reference = ReferenceBox.Text.Trim();
        ReferenceNumber = reference.Length > 0 ? reference : null;

        StatusText.Text = "PAYMENT RECEIVED";
        StatusText.Foreground = (System.Windows.Media.Brush)
            (Application.Current.TryFindResource("App.Success") ?? System.Windows.Media.Brushes.Green);

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>
    /// Hands the customer a paper slip of the same QR — nothing is saved by this click, and the
    /// slip itself says so, so it can never be mistaken for a bill.
    /// </summary>
    private async void OnPrintSlipClick(object sender, RoutedEventArgs e)
    {
        if (_company is null || _qr is null) return;

        PrintSlipButton.IsEnabled = false;
        try
        {
            var print = App.Services.GetRequiredService<IPrintService>();
            var ok = await print.PrintUpiSlipAsync(_company, _qr);

            PrintStatusText.Text = ok ? "Printed." : "No thermal printer is set up in Settings.";
            PrintStatusText.Foreground = (System.Windows.Media.Brush)(Application.Current.TryFindResource(
                ok ? "App.Success" : "App.Warning") ?? System.Windows.Media.Brushes.Gray);
            PrintStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            PrintSlipButton.IsEnabled = true;
        }
    }
}
