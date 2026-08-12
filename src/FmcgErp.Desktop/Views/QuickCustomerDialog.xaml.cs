using System.Windows;
using System.Windows.Input;
using FmcgErp.Core.Ledger;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Registers a customer without leaving the bill. Name only — a shop standing at the counter is
/// not going to wait while their GST number is typed in.
/// </summary>
public partial class QuickCustomerDialog : Window
{
    private readonly ICustomerLedgerService _ledger;
    private readonly ISessionService _session;

    public QuickCustomerDialog(string? initialName = null)
    {
        InitializeComponent();

        _ledger = App.Services.GetRequiredService<ICustomerLedgerService>();
        _session = App.Services.GetRequiredService<ISessionService>();

        NameBox.Text = initialName ?? "";

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>The customer to put on the bill — newly created, or an existing one chosen instead.</summary>
    public Party? Customer { get; private set; }

    /// <summary>Enter moves to the next field rather than saving a half-typed customer.</summary>
    private void OnFieldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if (ReferenceEquals(sender, NameBox))
        {
            e.Handled = true;
            MobileBox.Focus();
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowError("Give the customer a name.");
            NameBox.Focus();
            return;
        }

        var mobile = MobileBox.Text.Trim();
        mobile = mobile.Length == 0 ? null : mobile;

        SaveButton.IsEnabled = false;
        try
        {
            if (!await ConfirmNotADuplicateAsync(name, mobile)) return;

            Customer = await _ledger.CreateAsync(_session.CompanyId, new CustomerDetails
            {
                Name = name,
                Mobile = mobile,
            });

            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not create customer {Name}", name);
            ShowError(ex.Message);
            SaveButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Returns false when the dialog has already settled — either the cashier picked the
    /// existing customer, or they backed out.
    /// </summary>
    private async Task<bool> ConfirmNotADuplicateAsync(string name, string? mobile)
    {
        IReadOnlyList<LedgerParty> similar;
        try
        {
            similar = await _ledger.FindSimilarAsync(_session.CompanyId, name, mobile);
        }
        catch (Exception ex)
        {
            // A failed duplicate check must never stop a customer being created mid-bill.
            Log.Warning(ex, "Duplicate customer check failed for {Name}", name);
            return true;
        }

        if (similar.Count == 0) return true;

        var list = string.Join("\n", similar.Select(p =>
            string.IsNullOrWhiteSpace(p.Mobile) ? $"  • {p.Name}" : $"  • {p.Name} — {p.Mobile}"));

        var answer = MessageBox.Show(this,
            $"⚠ Customer already exists\n\n{list}\n\n" +
            "Use the existing customer?\n\n" +
            "Yes — put them on this bill.\n" +
            "No — create this as a new customer anyway.",
            "Customer already exists",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

        if (answer == MessageBoxResult.Yes)
        {
            Customer = await _ledger.GetPartyAsync(_session.CompanyId, similar[0].Id);
            DialogResult = Customer is not null;
            return false;
        }

        if (answer == MessageBoxResult.No) return true;

        // Cancelled: leave the dialog open so the name can be corrected.
        SaveButton.IsEnabled = true;
        NameBox.Focus();
        NameBox.SelectAll();
        return false;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
