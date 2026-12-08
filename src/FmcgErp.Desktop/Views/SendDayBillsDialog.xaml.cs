using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Allows generating, previewing, saving, and sharing a combined A4 PDF soft copy of all
/// completed bills for a selected calendar day.
/// </summary>
public partial class SendDayBillsDialog : Window
{
    private readonly IBillHistoryService _history;
    private readonly ISessionService _session;
    private readonly IPrintService _print;
    private readonly IDialogService? _dialogs;

    private DateOnly _date;
    private IReadOnlyList<SalesInvoice> _invoices = Array.Empty<SalesInvoice>();
    private string? _cachedPdfPath;
    private bool _isLoading;

    public SendDayBillsDialog(DateOnly? initialDate = null)
    {
        InitializeComponent();

        _history = App.Services.GetRequiredService<IBillHistoryService>();
        _session = App.Services.GetRequiredService<ISessionService>();
        _print = App.Services.GetRequiredService<IPrintService>();
        _dialogs = App.Services.GetService<IDialogService>();

        _date = initialDate ?? DateOnly.FromDateTime(DateTime.Today);
        DayPicker.SelectedDate = _date.ToDateTime(TimeOnly.MinValue);

        Loaded += async (_, _) => await LoadDayAsync();
    }

    private async Task LoadDayAsync()
    {
        if (_isLoading) return;
        _isLoading = true;

        LoadingBar.Visibility = Visibility.Visible;
        SetActionsEnabled(false);
        StatusText.Text = "Loading bills...";

        try
        {
            _cachedPdfPath = null;
            var companyId = _session.CompanyId;
            if (companyId == 0)
            {
                StatusText.Text = "No active company found.";
                return;
            }

            _invoices = await _history.GetDayInvoicesAsync(companyId, _date);

            RenderSummary();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load invoices for {Date}", _date);
            StatusText.Text = $"Error loading bills: {ex.Message}";
        }
        finally
        {
            LoadingBar.Visibility = Visibility.Collapsed;
            _isLoading = false;
        }
    }

    private void RenderSummary()
    {
        var dt = _date.ToDateTime(TimeOnly.MinValue);
        DateDisplayText.Text = dt.ToString("dddd, dd MMMM yyyy");

        if (_invoices.Count == 0)
        {
            EmptyPanel.Visibility = Visibility.Visible;
            SummaryPanel.Visibility = Visibility.Collapsed;
            BillsListCard.Visibility = Visibility.Collapsed;
            DayBillsGrid.ItemsSource = null;
            SelectedBillBox.Visibility = Visibility.Collapsed;
            InvoicesRangeText.Text = "0 bills";
            TotalAmountText.Text = "₹0.00";
            CashTotalText.Text = "₹0.00";
            OnlineTotalText.Text = "₹0.00";
            CreditTotalText.Text = "₹0.00";
            SetActionsEnabled(false);
            StatusText.Text = $"No completed bills found for {_date:dd/MM/yyyy}.";
            return;
        }

        EmptyPanel.Visibility = Visibility.Collapsed;
        SummaryPanel.Visibility = Visibility.Visible;
        BillsListCard.Visibility = Visibility.Visible;
        ListCountText.Text = $"{_invoices.Count} bills";

        var rows = _invoices.Select(i =>
        {
            var time = i.InvoiceDateUtc.ToLocalTime().ToString("hh:mm tt");
            var payment = SummarizePayments(i);
            var items = string.Join(", ", i.Lines.Select(l => $"{l.ProductName} ({l.Quantity:0.#} {l.UomCode})"));
            return new DayBillRow(i.Id, i.InvoiceNumber, time, i.CustomerName, i.Lines.Count, i.GrandTotal, payment, items);
        }).ToList();

        DayBillsGrid.ItemsSource = rows;
        if (rows.Count > 0) DayBillsGrid.SelectedIndex = 0;

        var firstNo = _invoices.First().InvoiceNumber;
        var lastNo = _invoices.Last().InvoiceNumber;
        InvoicesRangeText.Text = _invoices.Count == 1
            ? $"1 Bill ({firstNo})"
            : $"{_invoices.Count} Bills ({firstNo} to {lastNo})";

        var totalSales = _invoices.Sum(i => i.GrandTotal);
        TotalAmountText.Text = totalSales.ToString("₹#,##0.00");

        var cashPayments = _invoices.SelectMany(i => i.Payments)
            .Where(p => p.Mode == PaymentMode.Cash)
            .Sum(p => p.Amount);

        var onlinePayments = _invoices.SelectMany(i => i.Payments)
            .Where(p => p.Mode is PaymentMode.Upi or PaymentMode.Card or PaymentMode.BankTransfer or PaymentMode.Cheque)
            .Sum(p => p.Amount);

        var creditBalance = _invoices.Sum(i => i.BalanceAmount);

        CashTotalText.Text = cashPayments.ToString("₹#,##0.00");
        OnlineTotalText.Text = onlinePayments.ToString("₹#,##0.00");
        CreditTotalText.Text = creditBalance.ToString("₹#,##0.00");

        SetActionsEnabled(true);
        StatusText.Text = $"Ready. {_invoices.Count} bills found (Total ₹{totalSales:#,##0.00}).";
    }

    private void OnDayBillSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DayBillsGrid.SelectedItem is DayBillRow row)
        {
            SelectedBillBox.Visibility = Visibility.Visible;
            SelectedBillHeadingText.Text = $"{row.InvoiceNumber} · {row.CustomerName} · ₹{row.GrandTotal:N2} ({row.PaymentSummary})";
            SelectedBillItemsText.Text = string.IsNullOrEmpty(row.ItemsSummary) ? "No items recorded" : row.ItemsSummary;
        }
        else
        {
            SelectedBillBox.Visibility = Visibility.Collapsed;
        }
    }

    private static string SummarizePayments(SalesInvoice invoice)
    {
        if (invoice.Payments.Count == 0) return "Credit";
        var modes = invoice.Payments.Select(p => p.Mode).Distinct().ToList();
        if (modes.Count > 1) return "Split";
        return modes[0] switch
        {
            PaymentMode.Cash => "Cash",
            PaymentMode.Upi => "UPI",
            PaymentMode.Card => "Card",
            PaymentMode.Credit => "Credit",
            _ => modes[0].ToString()
        };
    }

    private void SetActionsEnabled(bool enabled)
    {
        PrintThermalBtn.IsEnabled = enabled;
        OpenPdfBtn.IsEnabled = enabled;
        SaveAsBtn.IsEnabled = enabled;
        ShowInFolderBtn.IsEnabled = enabled;
        WhatsAppBtn.IsEnabled = enabled;
        EmailBtn.IsEnabled = enabled;
    }

    private async void OnTodayClick(object sender, RoutedEventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (_date == today) return;
        _date = today;
        DayPicker.SelectedDate = today.ToDateTime(TimeOnly.MinValue);
        await LoadDayAsync();
    }

    private async void OnYesterdayClick(object sender, RoutedEventArgs e)
    {
        var yesterday = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));
        if (_date == yesterday) return;
        _date = yesterday;
        DayPicker.SelectedDate = yesterday.ToDateTime(TimeOnly.MinValue);
        await LoadDayAsync();
    }

    private async void OnDateSelectedChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DayPicker.SelectedDate is not { } selected) return;
        var newDate = DateOnly.FromDateTime(selected);
        if (_date == newDate && _invoices.Count > 0) return;

        _date = newDate;
        await LoadDayAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await LoadDayAsync();
    }

    private string GetSafeFileName()
    {
        var companyName = _session.Company?.Name ?? "Shop";
        var cleanName = string.Join("_", companyName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return $"Bills_{cleanName}_{_date:yyyy-MM-dd}.pdf";
    }

    private async Task<string?> EnsurePdfGeneratedAsync()
    {
        if (!string.IsNullOrEmpty(_cachedPdfPath) && File.Exists(_cachedPdfPath))
            return _cachedPdfPath;

        if (_invoices.Count == 0) return null;

        var company = _session.Company;
        if (company is null)
        {
            MessageBox.Show(this, "Company information is missing from current session.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        StatusText.Text = "Generating consolidated A4 PDF...";
        var fileName = GetSafeFileName();
        _cachedPdfPath = await _print.SaveBatchPdfAsync(company, _invoices, default, fileName);
        return _cachedPdfPath;
    }

    private async void OnPrintThermalClick(object sender, RoutedEventArgs e)
    {
        if (_session.Company is null || _invoices.Count == 0) return;

        var count = _invoices.Count;
        var confirm = MessageBox.Show(
            this,
            $"Are you sure you want to print all {count} bills for {_date:dd/MM/yyyy} directly to your POS machine?",
            "Print Day Bills",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        SetActionsEnabled(false);
        StatusText.Text = $"Printing {count} bills to POS printer...";
        try
        {
            var success = await _print.PrintBatchAsync(_session.Company, _invoices);
            if (success)
            {
                StatusText.Text = $"Successfully printed {count} bills to POS printer!";
            }
            else
            {
                StatusText.Text = "No POS thermal printer configured in Settings. Opening PDF instead...";
                OnOpenPdfClick(sender, e);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to batch print day bills to thermal printer");
            StatusText.Text = $"Error printing: {ex.Message}";
        }
        finally
        {
            SetActionsEnabled(true);
        }
    }

    private async void OnOpenPdfClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await EnsurePdfGeneratedAsync();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                StatusText.Text = "Failed to generate PDF.";
                return;
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            StatusText.Text = $"Opened: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to open PDF");
            StatusText.Text = $"Error opening PDF: {ex.Message}";
        }
    }

    private async void OnSaveAsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_session.Company is null || _invoices.Count == 0) return;

            var defaultName = GetSafeFileName();
            var dialog = new SaveFileDialog
            {
                Title = "Save Day Bills Soft Copy (PDF)",
                Filter = "PDF Document (*.pdf)|*.pdf|All Files (*.*)|*.*",
                FileName = defaultName
            };

            if (dialog.ShowDialog(this) != true) return;

            StatusText.Text = "Rendering and saving PDF...";
            var bytes = _print.RenderBatchPdf(_session.Company, _invoices);
            await File.WriteAllBytesAsync(dialog.FileName, bytes);

            StatusText.Text = $"Saved soft copy to: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save PDF as...");
            StatusText.Text = $"Error saving PDF: {ex.Message}";
        }
    }

    private async void OnShowInFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await EnsurePdfGeneratedAsync();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            Process.Start("explorer.exe", $"/select,\"{path}\"");
            StatusText.Text = $"Selected in folder: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to reveal in explorer");
            StatusText.Text = $"Error locating file: {ex.Message}";
        }
    }

    private async void OnSendWhatsAppClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await EnsurePdfGeneratedAsync();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            // Copy file to Windows Clipboard as file drop list so user can Ctrl+V in WhatsApp
            try
            {
                var dropList = new StringCollection { path };
                Clipboard.SetFileDropList(dropList);
            }
            catch (Exception clipEx)
            {
                Log.Warning(clipEx, "Could not set file drop list on clipboard");
            }

            var companyName = _session.Company?.Name ?? "Shop";
            var totalSales = _invoices.Sum(i => i.GrandTotal);

            var message = $"*Bills Soft Copy - {_date:dd/MM/yyyy}*\n" +
                          $"Shop: {companyName}\n" +
                          $"Total Bills: {_invoices.Count}\n" +
                          $"Total Sales: ₹{totalSales:#,##0.00}\n" +
                          $"(PDF file copied to clipboard! Paste using Ctrl+V to attach)";

            var url = $"https://wa.me/?text={Uri.EscapeDataString(message)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            StatusText.Text = "PDF copied to clipboard! In WhatsApp, select chat and press Ctrl+V to attach.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to prepare WhatsApp share");
            StatusText.Text = $"Error: {ex.Message}";
        }
    }

    private async void OnSendEmailClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await EnsurePdfGeneratedAsync();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            var companyName = _session.Company?.Name ?? "Shop";
            var totalSales = _invoices.Sum(i => i.GrandTotal);

            var subject = Uri.EscapeDataString($"Bills Soft Copy - {companyName} - {_date:dd/MM/yyyy}");
            var body = Uri.EscapeDataString(
                $"Dear Sir/Madam,\n\n" +
                $"Please find the summary of bills for {_date:dd/MM/yyyy} ({companyName}):\n\n" +
                $"• Total Bills: {_invoices.Count}\n" +
                $"• Total Sales: ₹{totalSales:#,##0.00}\n" +
                $"• Range: {_invoices.First().InvoiceNumber} to {_invoices.Last().InvoiceNumber}\n\n" +
                $"The consolidated PDF has been generated at:\n{path}\n\n" +
                $"Regards,\n{companyName}");

            var mailtoUri = $"mailto:?subject={subject}&body={body}";
            Process.Start(new ProcessStartInfo(mailtoUri) { UseShellExecute = true });

            StatusText.Text = $"Email client opened. Consolidated PDF file: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to launch email client");
            StatusText.Text = $"Error opening email: {ex.Message}";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

public sealed record DayBillRow(
    long Id,
    string InvoiceNumber,
    string TimeFormatted,
    string CustomerName,
    int ItemCount,
    decimal GrandTotal,
    string PaymentSummary,
    string ItemsSummary);
