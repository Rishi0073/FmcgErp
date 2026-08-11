using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Records what the customer actually paid.
///
/// Nothing is pre-filled, split or predicted. A wholesale customer might hand over part cash,
/// part UPI and leave the rest on account, and only the cashier knows the real figures — so the
/// dialog takes three free amounts and simply arithmetic-checks them against the bill.
/// </summary>
public partial class PaymentDialog : Window
{
    private readonly BillingViewModel _vm;
    private readonly BillTabViewModel _tab;
    private readonly decimal _total;

    private long? _invoiceId;

    public PaymentDialog(BillingViewModel vm, BillTabViewModel tab)
    {
        InitializeComponent();

        _vm = vm;
        _tab = tab;
        _total = tab.Total;

        TotalText.Text = _total.ToString("₹#,##0.00");
        SummaryText.Text = $"{tab.ItemCount} item(s) · {tab.CustomerLabel}";

        if (tab.HasCustomerDues)
        {
            DuesBanner.Visibility = Visibility.Visible;
            DuesText.Text = tab.CustomerOutstanding.ToString("₹#,##0.00");
        }

        // Credit needs a ledger to charge it to.
        var hasCustomer = tab.Customer is not null;
        CreditBox.IsEnabled = hasCustomer;
        CreditNote.Text = hasCustomer
            ? $"Anything left unpaid is added to {tab.Customer!.Name}'s outstanding."
            : "Select a customer on the bill to leave any amount on credit.";

        Loaded += (_, _) =>
        {
            CashBox.Focus();
            UpdateTotals();
        };
    }

    private void OnAmountChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void UpdateTotals()
    {
        if (AccountedText is null) return;

        var accounted = Cash + Online + Credit;
        var remaining = _total - accounted;

        AccountedText.Text = accounted.ToString("N2");

        if (remaining > 0m)
        {
            RemainingLabel.Text = "Remaining";
            RemainingText.Text = remaining.ToString("N2");
            RemainingText.Foreground = Brush("App.Warning");
        }
        else if (remaining < 0m)
        {
            // Over-tendered: the difference is change handed back, not revenue.
            RemainingLabel.Text = "Change to return";
            RemainingText.Text = Math.Abs(remaining).ToString("N2");
            RemainingText.Foreground = Brush("App.Success");
        }
        else
        {
            RemainingLabel.Text = "Remaining";
            RemainingText.Text = "0.00";
            RemainingText.Foreground = Brush("App.TextMuted");
        }

        ConfirmButton.Content = remaining > 0m && _tab.Customer is not null
            ? "SAVE — REST ON CREDIT"
            : "SAVE BILL";
    }

    private decimal Cash => Parse(CashBox);
    private decimal Online => Parse(OnlineBox);
    private decimal Credit => Parse(CreditBox);

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var accounted = Cash + Online + Credit;
        var remaining = _total - accounted;

        // A shortfall has to land somewhere. With a customer it becomes outstanding once the
        // cashier confirms; without one there is no ledger to carry it.
        if (remaining > 0m)
        {
            if (_tab.Customer is null)
            {
                MessageBox.Show(this,
                    $"₹{remaining:N2} is still unaccounted for.\n\n" +
                    "Select a customer on the bill to leave it as outstanding, " +
                    "or enter the full amount received.",
                    "Amount short", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (MessageBox.Show(this,
                    $"₹{remaining:N2} will be added to {_tab.Customer.Name}'s outstanding.\n\nContinue?",
                    "Leave on credit", MessageBoxButton.YesNo, MessageBoxImage.Question)
                != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var payments = new List<BillDraftPayment>();

        // Change given back is not income, so cash is capped at what the bill was worth.
        var overpaid = Math.Max(0m, -remaining);
        var recordedCash = Math.Max(0m, Cash - overpaid);

        if (recordedCash > 0m)
            payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = recordedCash });
        if (Online > 0m)
            payments.Add(new BillDraftPayment { Mode = PaymentMode.Upi, Amount = Online });

        // Credit is deliberately not a payment row: leaving it out is what makes the balance
        // fall to the customer's ledger inside BillingService.
        ConfirmButton.IsEnabled = false;
        var invoice = await _vm.CheckoutAsync(payments);

        if (invoice is null)
        {
            ConfirmButton.IsEnabled = true;
            return;
        }

        _invoiceId = invoice.Id;

        DoneNumberText.Text = invoice.InvoiceNumber;
        DoneAmountText.Text = invoice.GrandTotal.ToString("₹#,##0.00");
        DoneBalanceText.Text = invoice.BalanceAmount > 0m
            ? $"₹{invoice.BalanceAmount:N2} outstanding"
            : "";

        PayPanel.Visibility = Visibility.Collapsed;
        DonePanel.Visibility = Visibility.Visible;
        CustomerCopyButton.Focus();

        await _vm.AutoPrintIfEnabledAsync(invoice.Id);
    }

    private async void OnPrintCustomerClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is not null) await _vm.PrintAsync(_invoiceId.Value, null);
    }

    private async void OnPrintOfficeClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is not null) await _vm.PrintAsync(_invoiceId.Value, "Office Copy");
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        _vm.FinishActiveBill();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(TextBox box) =>
        decimal.TryParse(box.Text, out var value) && value > 0m ? value : 0m;

    private static Brush Brush(string key) =>
        (Brush)(Application.Current.TryFindResource(key) ?? Brushes.Gray);
}
