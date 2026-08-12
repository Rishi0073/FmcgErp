using System.Windows;
using FmcgErp.Core.Finance;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

/// <summary>Records money in or out that is not a customer bill — scrap sale, rent, petrol.</summary>
public partial class VoucherDialog : Window
{
    private readonly VoucherKind _kind;

    public VoucherDialog(VoucherKind kind, IReadOnlyList<string> categories)
    {
        InitializeComponent();

        _kind = kind;

        var isIncome = kind == VoucherKind.Income;
        Title = isIncome ? "Income voucher" : "Expense voucher";
        TitleText.Text = Title;
        SubtitleText.Text = isIncome
            ? "Money the shop received that is not a customer's bill payment."
            : "Money the shop paid out. This is a business expense, not a supplier payment — there is no supplier ledger here.";

        CategoryBox.ItemsSource = categories;
        DateBox.SelectedDate = DateTime.Today;

        Loaded += (_, _) => CategoryBox.Focus();
    }

    /// <summary>The completed entry, or null if the dialog was cancelled.</summary>
    public VoucherEntry? Entry { get; private set; }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var category = (CategoryBox.Text ?? "").Trim();
        if (category.Length == 0)
        {
            ShowError("Choose or type a category.");
            CategoryBox.Focus();
            return;
        }

        if (!decimal.TryParse(AmountBox.Text, out var amount) || amount <= 0m)
        {
            ShowError("Enter an amount greater than zero.");
            AmountBox.Focus();
            AmountBox.SelectAll();
            return;
        }

        // The date is stored as UTC midday rather than midnight: a plain local midnight can shift
        // to the previous day once converted, putting the voucher in the wrong day's summary.
        var date = (DateBox.SelectedDate ?? DateTime.Today).Date.AddHours(12);

        Entry = new VoucherEntry
        {
            Kind = _kind,
            Category = category,
            Description = string.IsNullOrWhiteSpace(DescriptionBox.Text)
                ? null
                : DescriptionBox.Text.Trim(),
            Amount = amount,
            Mode = OnlineRadio.IsChecked == true ? PaymentMode.Upi : PaymentMode.Cash,
            DateUtc = DateTime.SpecifyKind(date, DateTimeKind.Utc),
        };

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
