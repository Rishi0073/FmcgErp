using System.Windows;
using System.Windows.Controls;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

/// <summary>Takes a collection against what a customer owes, in whole or in part.</summary>
public partial class RecordPaymentDialog : Window
{
    private readonly decimal _outstanding;

    public RecordPaymentDialog(string customerName, decimal outstanding)
    {
        InitializeComponent();

        _outstanding = outstanding;

        OutstandingText.Text = outstanding.ToString("₹#,##0.00");
        NameText.Text = customerName;
        FullButton.Content = $"Pay full outstanding ({outstanding:N2})";

        Loaded += (_, _) =>
        {
            AmountBox.Focus();
            UpdateRemaining();
        };
    }

    public decimal Amount { get; private set; }
    public string? Reference { get; private set; }
    public string? Notes { get; private set; }

    public PaymentMode Mode => ModeBox.SelectedIndex switch
    {
        1 => PaymentMode.Upi,
        2 => PaymentMode.Cheque,
        3 => PaymentMode.BankTransfer,
        _ => PaymentMode.Cash,
    };

    private void OnAmountChanged(object sender, TextChangedEventArgs e) => UpdateRemaining();

    private void UpdateRemaining()
    {
        if (RemainingText is null) return;

        var entered = Parse(AmountBox.Text);
        var remaining = _outstanding - entered;

        RemainingText.Text = remaining switch
        {
            > 0m => $"Balance after this payment: ₹{remaining:N2}",
            0m => "This clears the account.",
            // Paying more than owed leaves the customer in credit with us, which is legitimate
            // — an advance against their next order.
            _ => $"₹{Math.Abs(remaining):N2} will be left as advance credit.",
        };
    }

    private void OnPayFullClick(object sender, RoutedEventArgs e)
    {
        AmountBox.Text = _outstanding.ToString("0.##");
        AmountBox.Focus();
        AmountBox.SelectAll();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var amount = Parse(AmountBox.Text);

        if (amount <= 0m)
        {
            ErrorText.Text = "Enter the amount received.";
            ErrorText.Visibility = Visibility.Visible;
            AmountBox.Focus();
            return;
        }

        Amount = amount;
        Reference = string.IsNullOrWhiteSpace(ReferenceBox.Text) ? null : ReferenceBox.Text.Trim();
        Notes = null;

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;
}
