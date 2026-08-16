using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using FmcgErp.Desktop.Localization;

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
    private SalesInvoice? _invoice;

    // Set once the cashier confirms a UPI QR scan actually got paid. Cleared whenever the
    // Online amount changes afterwards, so a stale reference can never attach to a different
    // figure than the one the customer actually scanned.
    private string? _upiReference;
    private decimal? _upiConfirmedAmount;

    /// <param name="preset">
    /// Which tender the cashier pressed on the counter — "cash", "upi" or "credit" fills that
    /// box with the whole bill, anything else opens blank for a split. A head start only:
    /// every figure stays editable and all the validation still runs.
    /// </param>
    public PaymentDialog(BillingViewModel vm, BillTabViewModel tab, string? preset = null)
    {
        InitializeComponent();

        _vm = vm;
        _tab = tab;
        _total = tab.Total;

        Loaded += (_, _) => ApplyPreset(preset);

        TotalText.Text = _total.ToString("₹#,##0.00");
        SummaryText.Text = $"{tab.ItemCount} {Tr.Get("Payment_Items")} · {tab.CustomerLabel}";

        if (tab.HasCustomerDues)
        {
            DuesBanner.Visibility = Visibility.Visible;
            DuesText.Text = tab.CustomerOutstanding.ToString("₹#,##0.00");
        }

        // Credit needs a ledger to charge it to.
        var hasCustomer = tab.Customer is not null;
        CreditBox.IsEnabled = hasCustomer;
        CreditNote.Text = hasCustomer
            ? string.Format(Tr.Get("Payment_CreditNoteCustomer"), tab.Customer!.Name)
            : Tr.Get("Payment_CreditNoteAnonymous");

        Loaded += (_, _) =>
        {
            CashBox.Focus();
            UpdateTotals();
            RefreshDraftPreview();
        };
    }

    private void ApplyPreset(string? preset)
    {
        var whole = _total.ToString("0.##");

        switch (preset)
        {
            case "cash":
                CashBox.Text = whole;
                CashBox.Focus();
                CashBox.SelectAll();
                break;

            case "upi":
                OnlineBox.Text = whole;
                OnlineBox.Focus();
                OnlineBox.SelectAll();
                break;

            case "credit":
                // Credit needs somebody to owe it; the button says so rather than silently
                // filling a box that cannot be saved.
                if (_tab.Customer is null)
                {
                    MessageBox.Show(this,
                        Tr.Get("Payment_ErrorNoCustomerCredit"),
                        Tr.Get("Payment_NoCustomerSelected"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    CashBox.Focus();
                    return;
                }

                CreditBox.Text = whole;
                CreditBox.Focus();
                CreditBox.SelectAll();
                break;
        }
    }

    private void OnAmountChanged(object sender, TextChangedEventArgs e)
    {
        // The QR that was scanned was baked for a specific figure. If the cashier edits the
        // Online amount afterwards, that confirmation no longer means anything.
        if (_upiConfirmedAmount is decimal confirmed && confirmed != Online)
        {
            _upiReference = null;
            _upiConfirmedAmount = null;
            UpiConfirmedText.Visibility = Visibility.Collapsed;
        }

        UpdateTotals();
        RefreshDraftPreview();
    }

    private void OnShowUpiQrClick(object sender, RoutedEventArgs e)
    {
        // Whatever is already in the Online box; if the cashier hasn't typed anything yet,
        // default to whatever of the bill isn't already covered by cash/credit.
        var amount = Online > 0m ? Online : Math.Max(0m, _total - Cash - Credit);
        if (amount <= 0m)
        {
            MessageBox.Show(this, Tr.Get("Payment_EnterOnlineAmountFirst"),
                Tr.Get("Payment_UpiPaymentTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new UpiQrDialog(amount) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        OnlineBox.TextChanged -= OnAmountChanged;
        OnlineBox.Text = amount.ToString("0.##");
        OnlineBox.TextChanged += OnAmountChanged;

        _upiReference = dialog.ReferenceNumber;
        _upiConfirmedAmount = amount;

        UpiConfirmedText.Text = _upiReference is null
            ? $"✓ {Tr.Get("Payment_UpiConfirmed")} ₹{amount:N2}"
            : $"✓ {Tr.Get("Payment_UpiConfirmed")} ₹{amount:N2} — {Tr.Get("Payment_UpiRef")} {_upiReference}";
        UpiConfirmedText.Visibility = Visibility.Visible;

        UpdateTotals();
        RefreshDraftPreview();
    }

    private void UpdateTotals()
    {
        if (AccountedText is null) return;

        var accounted = Cash + Online + Credit;
        var remaining = _total - accounted;

        AccountedText.Text = accounted.ToString("N2");

        if (remaining > 0m)
        {
            RemainingLabel.Text = Tr.Get("Payment_Remaining");
            RemainingText.Text = remaining.ToString("N2");
            RemainingText.Foreground = Brush("App.Warning");
        }
        else if (remaining < 0m)
        {
            // Cash alone can exceed the bill — that is a customer handing over a note and
            // getting change. UPI and credit cannot: there is no change to give on a transfer,
            // and over-crediting would invent money the customer never owed.
            if (Online <= 0m && Credit <= 0m)
            {
                RemainingLabel.Text = Tr.Get("Payment_ChangeToReturn");
                RemainingText.Text = Math.Abs(remaining).ToString("N2");
                RemainingText.Foreground = Brush("App.Success");
            }
            else
            {
                RemainingLabel.Text = Tr.Get("Payment_OverBy");
                RemainingText.Text = Math.Abs(remaining).ToString("N2");
                RemainingText.Foreground = Brush("App.Danger");
            }
        }
        else
        {
            RemainingLabel.Text = Tr.Get("Payment_Remaining");
            RemainingText.Text = "0.00";
            RemainingText.Foreground = Brush("App.TextMuted");
        }

        ConfirmButton.Content = remaining > 0m && _tab.Customer is not null
            ? Tr.Get("Payment_SaveRestOnCredit")
            : Tr.Get("Payment_SaveBill");
    }

    private decimal Cash => Parse(CashBox);
    private decimal Online => Parse(OnlineBox);
    private decimal Credit => Parse(CreditBox);

    /// <summary>
    /// The tenders as entered so far, in the same shape <see cref="OnConfirmClick"/> would save —
    /// minus its validation, since a draft is allowed to be incomplete or over/under while the
    /// cashier is still typing. Credit is deliberately left out, exactly as at save time: leaving
    /// it out is what shows the shortfall as still outstanding on the preview.
    /// </summary>
    private List<BillDraftPayment> BuildDraftPayments()
    {
        var payments = new List<BillDraftPayment>();

        if (Cash > 0m) payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = Cash });
        if (Online > 0m)
        {
            var reference = _upiConfirmedAmount == Online ? _upiReference : null;
            payments.Add(new BillDraftPayment
            {
                Mode = PaymentMode.Upi, Amount = Online, ReferenceNumber = reference,
            });
        }

        return payments;
    }

    /// <summary>
    /// Redraws the right-hand preview from whatever is on the bill and typed into the boxes right
    /// now. Nothing here saves or reserves anything — the same draft can be rebuilt every
    /// keystroke.
    /// </summary>
    private void RefreshDraftPreview()
    {
        if (DraftPreviewText is null) return;

        var invoice = _vm.BuildDraftPreview(BuildDraftPayments());
        if (invoice is null)
        {
            DraftPreviewPaper.Visibility = Visibility.Collapsed;
            DraftA4NoticeText.Visibility = Visibility.Collapsed;
            DraftEmptyText.Visibility = Visibility.Visible;
            return;
        }

        DraftEmptyText.Visibility = Visibility.Collapsed;

        var text = _vm.BuildReceiptPreview(invoice, Tr.Get("Payment_PreviewNotBill"));
        if (text is null)
        {
            DraftPreviewPaper.Visibility = Visibility.Collapsed;
            DraftA4NoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            DraftPreviewText.Text = text;
            DraftPreviewPaper.Visibility = Visibility.Visible;
            DraftA4NoticeText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Prints the same not-yet-saved receipt shown in the preview.</summary>
    private async void OnPrintPreviewClick(object sender, RoutedEventArgs e)
    {
        var invoice = _vm.BuildDraftPreview(BuildDraftPayments());
        if (invoice is null) return;

        PrintPreviewButton.IsEnabled = false;
        try
        {
            var ok = await _vm.PrintDraftAsync(invoice);
            DraftPrintStatusText.Text = ok ? Tr.Get("Payment_Printed") : Tr.Get("Payment_NoThermalPrinter");
            DraftPrintStatusText.Foreground = Brush(ok ? "App.Success" : "App.Warning");
            DraftPrintStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            PrintPreviewButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Puts the whole bill on the customer's account: nothing received now, the full amount owed.
    /// </summary>
    private void OnCreditClick(object sender, RoutedEventArgs e)
    {
        if (_tab.Customer is null)
        {
            MessageBox.Show(this,
                Tr.Get("Payment_ErrorNoCustomerCreditDesc"),
                Tr.Get("Payment_NoCustomerSelected"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CashBox.Text = "";
        OnlineBox.Text = "";
        CreditBox.Text = _total.ToString("0.##");

        CreditBox.Focus();
        CreditBox.SelectAll();
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var accounted = Cash + Online + Credit;

        // Anything beyond the bill has to be corrected rather than quietly absorbed. Cash alone
        // is the exception: over-tendering it is just change across the counter.
        if (accounted > _total && (Online > 0m || Credit > 0m))
        {
            MessageBox.Show(this,
                string.Format(Tr.Get("Payment_AmountExceedsTotal"), _total, accounted),
                Tr.Get("Payment_TooMuchEntered"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Credit is owed by a named customer or it is not credit at all.
        if (Credit > 0m && _tab.Customer is null)
        {
            MessageBox.Show(this,
                Tr.Get("Payment_ErrorNoCustomerCredit"),
                Tr.Get("Payment_NoCustomerSelected"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var remaining = _total - accounted;

        // A shortfall has to land somewhere. With a customer it becomes outstanding once the
        // cashier confirms; without one there is no ledger to carry it.
        if (remaining > 0m)
        {
            if (_tab.Customer is null)
            {
                MessageBox.Show(this,
                    string.Format(Tr.Get("Payment_UnaccountedDesc"), remaining),
                    Tr.Get("Payment_AmountShort"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (MessageBox.Show(this,
                    string.Format(Tr.Get("Payment_ConfirmCreditDesc"), remaining, _tab.Customer.Name),
                    Tr.Get("Payment_LeaveOnCredit"), MessageBoxButton.YesNo, MessageBoxImage.Question)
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
        {
            // Only a reference collected for this exact amount travels with the payment — the
            // TextChanged handler already clears it the moment the figure stops matching.
            var reference = _upiConfirmedAmount == Online ? _upiReference : null;
            payments.Add(new BillDraftPayment
            {
                Mode = PaymentMode.Upi, Amount = Online, ReferenceNumber = reference,
            });
        }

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
        _invoice = invoice;

        DoneNumberText.Text = $"{Tr.Get("Payment_BillNo")}: {invoice.InvoiceNumber}";
        DoneAmountText.Text = invoice.GrandTotal.ToString("₹#,##0.00");
        DoneBalanceText.Text = invoice.BalanceAmount > 0m
            ? $"₹{invoice.BalanceAmount:N2} {Tr.Get("Payment_Outstanding")}"
            : "";

        // Offered whenever there is a UPI figure to ask for — either money still outstanding, or
        // an Online/UPI amount the customer has yet to actually send.
        var qrAmount = _vm.UpiQrAmountFor(invoice);
        if (qrAmount > 0m && _vm.HasUpiId)
        {
            PrintQrCheck.IsChecked = _vm.PrintUpiQrByDefault;
            PrintQrCheck.Visibility = Visibility.Visible;
            PrintQrHint.Text = string.Format(Tr.Get("Payment_QrHint"), qrAmount);
            PrintQrHint.Visibility = Visibility.Visible;
        }

        ShowReceiptPreview(invoice);

        PayPanel.Visibility = Visibility.Collapsed;
        DonePanel.Visibility = Visibility.Visible;

        if (_vm.AutoPrintAfterPayment)
        {
            // The owner asked for silent printing — the cashier should not have to press
            // anything before the receipt is already coming out of the printer.
            var printed = await _vm.AutoPrintIfEnabledAsync(invoice.Id);
            DoneHeadingText.Text = Tr.Get("Payment_BillPrinted");
            ShowPrintedStatus(printed);
        }
        else
        {
            CustomerCopyButton.Focus();
        }
    }

    /// <summary>Ticking the QR on or off redraws the preview, so it always matches what prints.</summary>
    private void OnPrintQrToggled(object sender, RoutedEventArgs e)
    {
        if (_invoice is not null) ShowReceiptPreview(_invoice);
    }

    /// <summary>Whether this print should carry a QR: the tick if shown, else the saved default.</summary>
    private bool PrintQr =>
        PrintQrCheck.Visibility == Visibility.Visible && PrintQrCheck.IsChecked == true;

    /// <summary>Renders the receipt exactly as the configured printer would lay it out.</summary>
    private void ShowReceiptPreview(SalesInvoice invoice)
    {
        var text = _vm.BuildReceiptPreview(invoice, printUpiQr: PrintQr);

        if (text is null)
        {
            PreviewPaper.Visibility = Visibility.Collapsed;
            A4NoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewText.Text = text;
            PreviewPaper.Visibility = Visibility.Visible;
            A4NoticeText.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowPrintedStatus(bool printed)
    {
        PrintStatusText.Text = printed ? $"✓ {Tr.Get("Payment_PrintedSuccessfully")}" : "";
        PrintStatusText.Visibility = printed ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnPrintCustomerClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is null) return;
        ShowPrintedStatus(await _vm.PrintAsync(_invoiceId.Value, null, PrintQr));
    }

    private async void OnPrintOfficeClick(object sender, RoutedEventArgs e)
    {
        // The office copy is the shop's own record; a scan-to-pay code on it would only invite
        // someone to pay against the file copy.
        if (_invoiceId is null) return;
        ShowPrintedStatus(await _vm.PrintAsync(_invoiceId.Value, "Office Copy", printUpiQr: false));
    }

    private async void OnPrintTwoCopiesClick(object sender, RoutedEventArgs e)
    {
        if (_invoiceId is null) return;
        ShowPrintedStatus(await _vm.PrintAllCopiesAsync(_invoiceId.Value, PrintQr));
    }

    private async void OnReprintClick(object sender, RoutedEventArgs e)
    {
        // A reprint carries the same bill number as the original — nothing here creates a new
        // invoice, it just sends the saved one to the printer again.
        if (_invoiceId is null) return;
        ShowPrintedStatus(await _vm.PrintAllCopiesAsync(_invoiceId.Value, PrintQr));
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        _vm.FinishActiveBill();
        DialogResult = true;
    }

    /// <summary>Leaves the completed tab as it is — for when the cashier wants to check
    /// something else before starting the next bill.</summary>
    private void OnCloseOnlyClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(TextBox box) =>
        decimal.TryParse(box.Text, out var value) && value > 0m ? value : 0m;

    private static Brush Brush(string key) =>
        (Brush)(Application.Current.TryFindResource(key) ?? Brushes.Gray);
}
