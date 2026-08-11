using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Ledger;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Adds or edits a customer, including the dues they were already carrying before this software
/// was installed.
/// </summary>
public partial class CustomerDialog : Window
{
    private readonly ICustomerLedgerService _ledger;
    private readonly ISessionService _session;
    private readonly int? _editingId;

    private decimal _originalOpening;

    public CustomerDialog() : this(null) { }

    public CustomerDialog(int? partyId)
    {
        InitializeComponent();

        _ledger = App.Services.GetRequiredService<ICustomerLedgerService>();
        _session = App.Services.GetRequiredService<ISessionService>();
        _editingId = partyId;

        Loaded += async (_, _) =>
        {
            if (_editingId is int id) await LoadAsync(id);
            else UpdateOpeningHint();

            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public int? SavedId { get; private set; }

    private async Task LoadAsync(int id)
    {
        TitleText.Text = "Edit customer";
        Title = "Edit customer";
        SaveButton.Content = "Save changes";

        var party = await _ledger.GetPartyAsync(_session.CompanyId, id);
        if (party is null) return;

        NameBox.Text = party.Name;
        MobileBox.Text = party.Mobile;
        CityBox.Text = party.City;
        AddressBox.Text = party.Address;
        CreditLimitBox.Text = party.CreditLimit > 0m ? party.CreditLimit.ToString("0.##") : "";

        TypeBox.SelectedIndex = party.Type == PartyType.Feriwala
            ? 2
            : party.PriceTier == PriceTier.Wholesale ? 1 : 0;

        _originalOpening = party.OpeningBalance;
        OpeningBalanceBox.Text = party.OpeningBalance != 0m
            ? party.OpeningBalance.ToString("0.##")
            : "";

        UpdateOpeningHint();
    }

    private void OnOpeningBalanceChanged(object sender, TextChangedEventArgs e) =>
        UpdateOpeningHint();

    private void UpdateOpeningHint()
    {
        if (OpeningHint is null) return;

        var entered = Parse(OpeningBalanceBox.Text);

        if (_editingId is null)
        {
            OpeningHint.Text = entered > 0m
                ? $"They will start with ₹{entered:N2} outstanding."
                : "Leave blank if they owe nothing from before.";
            return;
        }

        // On an edit, spell out the correction so nobody is surprised by the balance moving.
        var delta = entered - _originalOpening;
        OpeningHint.Text = delta switch
        {
            0m => "Unchanged.",
            > 0m => $"Their balance will go up by ₹{delta:N2}.",
            _ => $"Their balance will come down by ₹{Math.Abs(delta):N2}.",
        };
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ErrorText.Text = "Give the customer a name.";
            ErrorText.Visibility = Visibility.Visible;
            NameBox.Focus();
            return;
        }

        var details = new CustomerDetails
        {
            Name = name,
            Mobile = MobileBox.Text,
            City = CityBox.Text,
            Address = AddressBox.Text,
            Type = TypeBox.SelectedIndex == 2 ? PartyType.Feriwala : PartyType.Customer,
            PriceTier = TypeBox.SelectedIndex switch
            {
                1 => PriceTier.Wholesale,
                2 => PriceTier.Feriwala,
                _ => PriceTier.Retail,
            },
            CreditLimit = Parse(CreditLimitBox.Text),
            OpeningBalance = Parse(OpeningBalanceBox.Text),
        };

        SaveButton.IsEnabled = false;
        try
        {
            if (_editingId is int id)
            {
                await _ledger.UpdateAsync(_session.CompanyId, id, details);
                SavedId = id;
            }
            else
            {
                var created = await _ledger.CreateAsync(_session.CompanyId, details);
                SavedId = created.Id;
            }

            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save customer {Name}", name);
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal Parse(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;
}
