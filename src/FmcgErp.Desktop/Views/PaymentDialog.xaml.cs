using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FmcgErp.Core.Billing;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

public partial class PaymentDialog : Window
{
    private readonly decimal _grandTotal;
    private readonly bool _customerSelected;

    public PaymentDialog(decimal grandTotal, bool customerSelected)
    {
        InitializeComponent();

        _grandTotal = grandTotal;
        _customerSelected = customerSelected;

        TotalText.Text = grandTotal.ToString("N2");
        CashBox.Text = grandTotal.ToString("0.00");

        CreditHint.Text = customerSelected
            ? "Added to the customer's ledger"
            : "Pick a customer first";
        CreditBox.IsEnabled = customerSelected;

        Loaded += (_, _) =>
        {
            CashBox.Focus();
            CashBox.SelectAll();
        };

        UpdateTotals();
    }

    public List<BillDraftPayment> Payments { get; } = new();
    public bool PrintReceipt => PrintCheck.IsChecked == true;

    private void OnAmountChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void UpdateTotals()
    {
        // Guard against the handler firing while XAML is still initialising the fields.
        if (TenderedText is null) return;

        var tendered = Parse(CashBox) + Parse(UpiBox) + Parse(CardBox) + Parse(CreditBox);
        var difference = tendered - _grandTotal;

        TenderedText.Text = tendered.ToString("N2");

        if (difference >= 0m)
        {
            BalanceLabel.Text = "Change due";
            BalanceText.Text = difference.ToString("N2");
            BalanceText.Foreground = Brush("App.Success");
        }
        else
        {
            BalanceLabel.Text = _customerSelected ? "Goes on credit" : "Short by";
            BalanceText.Text = Math.Abs(difference).ToString("N2");
            BalanceText.Foreground = Brush(_customerSelected ? "App.Warning" : "App.Danger");
        }

        // An unpaid remainder is only allowed when there is a customer ledger to charge it to.
        ConfirmButton.IsEnabled = difference >= 0m || _customerSelected;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        Payments.Clear();

        var cash = Parse(CashBox);
        var upi = Parse(UpiBox);
        var card = Parse(CardBox);
        var credit = Parse(CreditBox);
        var tendered = cash + upi + card + credit;

        // Change given back is not revenue: record only what the bill was actually worth.
        if (cash > 0m)
        {
            var overpaid = Math.Max(0m, tendered - _grandTotal);
            var recordedCash = Math.Max(0m, cash - overpaid);
            if (recordedCash > 0m)
                Payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = recordedCash });
        }

        if (upi > 0m) Payments.Add(new BillDraftPayment { Mode = PaymentMode.Upi, Amount = upi });
        if (card > 0m) Payments.Add(new BillDraftPayment { Mode = PaymentMode.Card, Amount = card });
        if (credit > 0m)
            Payments.Add(new BillDraftPayment { Mode = PaymentMode.Credit, Amount = credit });

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(TextBox box) =>
        decimal.TryParse(box.Text, out var value) && value > 0m ? value : 0m;

    private static Brush Brush(string key) =>
        (Brush)(Application.Current.TryFindResource(key) ?? Brushes.Gray);
}
