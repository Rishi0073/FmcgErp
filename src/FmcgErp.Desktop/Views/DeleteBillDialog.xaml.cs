using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Security;
using FmcgErp.Data;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Five separate stages, each of which can only be passed by doing the thing it asks — typing a
/// reason, reading the actual bill, reading the consequence, proving it is really the admin at
/// the keyboard, and typing the word "DELETE" by hand. Cancelling at any point leaves the bill
/// completely untouched: nothing here writes anything until the very last click succeeds.
/// </summary>
public partial class DeleteBillDialog : Window
{
    private readonly SalesInvoice _invoice;
    private readonly IBillHistoryService _history;
    private readonly ISessionService _session;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    private int _stage;
    private bool _passwordVerified;

    public DeleteBillDialog(SalesInvoice invoice)
    {
        InitializeComponent();

        _invoice = invoice;
        _history = App.Services.GetRequiredService<IBillHistoryService>();
        _session = App.Services.GetRequiredService<ISessionService>();
        _dbFactory = App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

        Stage1Text.Text = string.Format(Tr.Get("DeleteBill_Stage1Format"), invoice.InvoiceNumber);

        ReviewNumberText.Text = invoice.InvoiceNumber;
        ReviewCustomerText.Text = invoice.CustomerName;
        ReviewLines.ItemsSource = invoice.Lines.OrderBy(l => l.LineNumber).ToList();
        ReviewTotalText.Text = invoice.GrandTotal.ToString("₹#,##0.00");
        ReviewPaymentText.Text = invoice.Payments.Count == 0
            ? Tr.Get("DeleteBill_NoPayments")
            : string.Join(" + ", invoice.Payments.Select(p => $"{p.Mode} ₹{p.Amount:N2}")) +
              (invoice.BalanceAmount > 0m ? string.Format(Tr.Get("DeleteBill_OutstandingSuffixFormat"), invoice.BalanceAmount) : "");

        RenderStage();
    }

    private void RenderStage()
    {
        Stage1Panel.Visibility = _stage == 0 ? Visibility.Visible : Visibility.Collapsed;
        Stage2Panel.Visibility = _stage == 1 ? Visibility.Visible : Visibility.Collapsed;
        Stage3Panel.Visibility = _stage == 2 ? Visibility.Visible : Visibility.Collapsed;
        Stage4Panel.Visibility = _stage == 3 ? Visibility.Visible : Visibility.Collapsed;
        Stage5Panel.Visibility = _stage == 4 ? Visibility.Visible : Visibility.Collapsed;

        StepText.Text = string.Format(Tr.Get("DeleteBill_StepFormat"), _stage + 1);
        TitleText.Text = _stage switch
        {
            0 => Tr.Get("DeleteBill_Stage0Title"),
            1 => Tr.Get("DeleteBill_Stage1Title"),
            2 => Tr.Get("DeleteBill_Stage2Title"),
            3 => Tr.Get("DeleteBill_Stage3Title"),
            4 => Tr.Get("DeleteBill_Stage4Title"),
            _ => "",
        };

        PrimaryButton.Content = _stage == 4 ? Tr.Get("DeleteBill_DeletePermanently") : Tr.Get("DeleteBill_Continue");
        PrimaryButton.Style = (Style)FindResource(_stage == 4 ? "DangerButton" : "SuccessButton");

        PrimaryButton.IsEnabled = _stage switch
        {
            0 => !string.IsNullOrWhiteSpace(ReasonBox.Text),
            // Continue starts password verification; requiring a verified password here
            // would leave the button disabled before verification can run.
            3 => !string.IsNullOrWhiteSpace(PasswordBox.Password),
            4 => DeleteTypeBox.Text.Trim() == "DELETE",
            _ => true,
        };
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        _passwordVerified = false;
        PasswordErrorText.Visibility = Visibility.Collapsed;
        RenderStage();
    }

    private void OnDeleteTypeChanged(object sender, TextChangedEventArgs e) => RenderStage();

    private void OnReasonChanged(object sender, TextChangedEventArgs e) => RenderStage();

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        switch (_stage)
        {
            case 0:
                if (string.IsNullOrWhiteSpace(ReasonBox.Text))
                {
                    MessageBox.Show(this, Tr.Get("DeleteBill_ReasonRequiredMsg"),
                        Tr.Get("DeleteBill_ReasonRequiredTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _stage = 1;
                RenderStage();
                return;

            case 1:
            case 2:
                _stage++;
                RenderStage();
                return;

            case 3:
                await VerifyPasswordAsync();
                return;

            case 4:
                await FinishDeleteAsync();
                return;
        }
    }

    private async Task VerifyPasswordAsync()
    {
        var user = _session.User;
        if (user is null) return;

        // Verifying against the currently signed-in account rather than prompting for any
        // username: whoever is at the till right now has to be the Owner/Admin — a cashier
        // handing the keyboard to someone else to type a password would still need that
        // person's account to already be the one signed in.
        if (user.Role is not (UserRole.Owner or UserRole.Admin))
        {
            PasswordErrorText.Text = Tr.Get("DeleteBill_RoleErrorMsg");
            PasswordErrorText.Visibility = Visibility.Visible;
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var stored = await db.Users
            .FirstOrDefaultAsync(u => u.Id == user.Id && u.CompanyId == _session.CompanyId);

        var ok = stored is not null
                  && PasswordHasher.Verify(PasswordBox.Password, stored.PasswordHash, stored.PasswordSalt);

        if (!ok)
        {
            PasswordErrorText.Text = Tr.Get("DeleteBill_IncorrectPasswordMsg");
            PasswordErrorText.Visibility = Visibility.Visible;
            PasswordBox.Clear();
            return;
        }

        _passwordVerified = true;
        PasswordErrorText.Visibility = Visibility.Collapsed;
        _stage = 4;
        RenderStage();
    }

    private async Task FinishDeleteAsync()
    {
        PrimaryButton.IsEnabled = false;
        try
        {
            await _history.DeleteAsync(
                _session.CompanyId, _invoice.Id, _session.User?.Id,
                _session.User?.Role ?? UserRole.Cashier, ReasonBox.Text.Trim());

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, string.Format(Tr.Get("DeleteBill_DeleteFailedMsg"), ex.Message),
                Tr.Get("DeleteBill_DeleteFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            PrimaryButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
