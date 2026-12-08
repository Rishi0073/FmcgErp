using System.Windows;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// The read-only view of one bill, plus the doors into Reprint, Edit and Delete. Edit and
/// Delete are hidden for anyone below Admin — the real gate is in
/// <see cref="IBillHistoryService"/> itself, this is just so a cashier is not shown a button
/// that would only reject them.
/// </summary>
public partial class BillDetailDialog : Window
{
    private readonly long _invoiceId;
    private readonly IBillHistoryService _history;
    private readonly ISessionService _session;
    private SalesInvoice? _invoice;

    public BillDetailDialog(long invoiceId)
    {
        InitializeComponent();

        _invoiceId = invoiceId;
        _history = App.Services.GetRequiredService<IBillHistoryService>();
        _session = App.Services.GetRequiredService<ISessionService>();

        var canManage = _session.Can(UserRole.Admin);
        EditButton.Visibility = canManage ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = canManage ? Visibility.Visible : Visibility.Collapsed;

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _invoice = await _history.GetDetailAsync(_session.CompanyId, _invoiceId);
        if (_invoice is null)
        {
            MessageBox.Show(this, Tr.Get("BillDetail_NotFoundMsg"), Tr.Get("BillDetail_Title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            DialogResult = false;
            return;
        }

        Render(_invoice);
    }

    private void Render(SalesInvoice invoice)
    {
        NumberText.Text = invoice.InvoiceNumber;
        DateText.Text = invoice.InvoiceDateUtc.ToLocalTime().ToString("dd MMM yyyy, hh:mm tt");

        CustomerText.Text = invoice.CustomerName;
        MobileText.Text = invoice.CustomerMobile ?? "";

        TotalText.Text = invoice.GrandTotal.ToString("₹#,##0.00");
        BalanceText.Text = invoice.BalanceAmount > 0m
            ? string.Format(Tr.Get("BillDetail_OutstandingFormat"), invoice.BalanceAmount) : "";

        LinesGrid.ItemsSource = invoice.Lines.OrderBy(l => l.LineNumber).ToList();

        PaymentsList.ItemsSource = invoice.Payments;
        NoPaymentText.Visibility = invoice.Payments.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;

        var isCancelled = invoice.Status == InvoiceStatus.Cancelled;
        DeletedBanner.Visibility = isCancelled ? Visibility.Visible : Visibility.Collapsed;

        // A deleted bill is a frozen record — nothing further can be done to it from here.
        if (isCancelled)
        {
            EditButton.Visibility = Visibility.Collapsed;
            DeleteButton.Visibility = Visibility.Collapsed;
            ReprintButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnReprintClick(object sender, RoutedEventArgs e)
    {
        if (_invoice is null) return;

        var shell = App.Services.GetRequiredService<ShellViewModel>();
        var ok = await shell.Billing.PrintAsync(_invoice.Id, null);

        if (!ok)
        {
            MessageBox.Show(this, Tr.Get("BillDetail_ReprintErrMsg"),
                Tr.Get("BillDetail_ReprintErrTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (_invoice is null) return;

        var dialog = new EditBillDialog(_invoice.Id) { Owner = this };
        if (dialog.ShowDialog() == true) _ = LoadAsync();
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_invoice is null) return;

        var dialog = new DeleteBillDialog(_invoice) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Log.Information("Bill {Number} deleted from Bill History", _invoice.InvoiceNumber);
            DialogResult = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
