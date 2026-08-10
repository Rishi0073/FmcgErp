using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Two steps and no typing: pick how the customer paid, then print. The whole bill goes to the
/// chosen tender — splitting a wholesale counter bill across two methods is rare enough that
/// making it a special case would slow down every ordinary sale.
/// </summary>
public partial class PaymentDialog : Window
{
    private readonly BillingViewModel _vm;
    private readonly BillTabViewModel _tab;

    private long? _invoiceId;

    public PaymentDialog(BillingViewModel vm, BillTabViewModel tab)
    {
        InitializeComponent();

        _vm = vm;
        _tab = tab;

        TotalText.Text = tab.Total.ToString("₹#,##0.00");
        SummaryText.Text = $"{tab.ItemCount} item(s) · {tab.CustomerLabel}";

        // Credit needs a ledger to charge, which means a named customer.
        var hasCustomer = tab.Customer is not null;
        CreditButton.IsEnabled = hasCustomer;
        CreditNote.Text = hasCustomer
            ? $"Credit adds ₹{tab.Total:N2} to {tab.Customer!.Name}'s outstanding."
            : "Select a customer on the bill to sell on credit.";

        Loaded += (_, _) => CashButton.Focus();
    }

    private async void OnTenderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        if (!Enum.TryParse<PaymentMode>(tag, out var mode)) return;

        foreach (var button in FindTenderButtons()) button.IsEnabled = false;

        // Credit is recorded as unpaid so the balance lands on the customer's ledger.
        var payments = mode == PaymentMode.Credit
            ? Array.Empty<BillDraftPayment>()
            : [new BillDraftPayment { Mode = mode, Amount = _tab.Total }];

        var invoice = await _vm.CheckoutAsync(payments);

        if (invoice is null)
        {
            foreach (var button in FindTenderButtons()) button.IsEnabled = true;
            CreditButton.IsEnabled = _tab.Customer is not null;
            return;
        }

        _invoiceId = invoice.Id;

        DoneNumberText.Text = invoice.InvoiceNumber;
        DoneAmountText.Text = invoice.GrandTotal.ToString("₹#,##0.00");

        PayPanel.Visibility = Visibility.Collapsed;
        DonePanel.Visibility = Visibility.Visible;
        CustomerCopyButton.Focus();
    }

    private IEnumerable<Button> FindTenderButtons() => TenderGrid.Children.OfType<Button>();

    private async void OnPrintCustomerClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is null) return;
        await _vm.PrintAsync(_invoiceId.Value, "Customer Copy");
    }

    private async void OnPrintOfficeClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is null) return;
        await _vm.PrintAsync(_invoiceId.Value, "Office Copy");
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        // The bill is settled, so retire the tab and leave a clean one ready.
        _vm.FinishActiveBill();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
