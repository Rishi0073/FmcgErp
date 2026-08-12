using System.Windows;
using FmcgErp.Core.Sales;

namespace FmcgErp.Desktop.Views;

/// <summary>The day's takings, for the owner to check before shutting the counter.</summary>
public partial class DayClosingDialog : Window
{
    public DayClosingDialog(DayClosing closing)
    {
        InitializeComponent();

        DateText.Text = closing.Date.ToDateTime(TimeOnly.MinValue).ToString("dddd, dd MMMM yyyy");

        BillCountText.Text = closing.BillCount.ToString();
        TotalSalesText.Text = closing.TotalSales.ToString("₹#,##0.00");
        CancelledText.Text = closing.CancelledBills.ToString();

        CashText.Text = closing.Cash.ToString("₹#,##0.00");
        OnlineText.Text = closing.Online.ToString("₹#,##0.00");
        CreditText.Text = closing.Credit.ToString("₹#,##0.00");

        CollectedCashText.Text = closing.CollectionsCash.ToString("₹#,##0.00");
        CollectedOnlineText.Text = closing.CollectionsOnline.ToString("₹#,##0.00");

        // Sales cash plus cash collected against old dues: what should physically be there.
        DrawerText.Text = closing.CashInHand.ToString("₹#,##0.00");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
