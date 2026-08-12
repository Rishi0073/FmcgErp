using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Ledger;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

public partial class CustomersViewModel : ObservableObject
{
    private readonly ICustomerLedgerService _ledger;
    private readonly ISessionService _session;
    private readonly IDialogService _dialogs;

    public CustomersViewModel(
        ICustomerLedgerService ledger, ISessionService session, IDialogService dialogs)
    {
        _ledger = ledger;
        _session = session;
        _dialogs = dialogs;
    }

    public ObservableCollection<LedgerParty> Parties { get; } = new();
    public ObservableCollection<LedgerEntry> Entries { get; } = new();

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _duesOnly;
    [ObservableProperty] private LedgerParty? _selectedParty;
    [ObservableProperty] private LedgerSummary? _ledgerSummary;
    [ObservableProperty] private bool _isBusy;

    public decimal TotalOutstanding => Parties.Sum(p => p.Outstanding);
    public int DueCount => Parties.Count(p => p.HasDues);

    public int CompanyId => _session.CompanyId;

    public bool HasSelection => SelectedParty is not null;
    public string SelectedName => SelectedParty?.Name ?? "";
    public string SelectedMobile => SelectedParty?.Mobile ?? "";

    /// <summary>Shown only in the office; a customer's type never reaches their bill.</summary>
    public string SelectedType => SelectedParty is null
        ? ""
        : SelectedParty.Type == PartyType.Feriwala
            ? "Feriwala"
            : SelectedParty.PriceTier.ToString();

    public decimal SelectedOutstanding => LedgerSummary?.Outstanding ?? 0m;
    public decimal SelectedBilled => LedgerSummary?.TotalBilled ?? 0m;
    public decimal SelectedPaid => LedgerSummary?.TotalPaid ?? 0m;
    public bool SelectedHasDues => SelectedOutstanding > 0m;

    public bool IsOverLimit => SelectedParty?.IsOverLimit == true;

    public string CreditLimitLabel => SelectedParty is null || SelectedParty.CreditLimit <= 0m
        ? "No credit limit set"
        : $"Credit limit {SelectedParty.CreditLimit:N0}";

    partial void OnSearchChanged(string value) => _ = LoadAsync();
    partial void OnDuesOnlyChanged(bool value) => _ = LoadAsync();

    partial void OnSelectedPartyChanged(LedgerParty? value) => _ = LoadLedgerAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_session.CompanyId == 0) return;

        IsBusy = true;
        try
        {
            var previous = SelectedParty?.Id;

            var parties = await _ledger.GetPartiesAsync(_session.CompanyId, Search, DuesOnly);

            Parties.Clear();
            foreach (var party in parties) Parties.Add(party);

            OnPropertyChanged(nameof(TotalOutstanding));
            OnPropertyChanged(nameof(DueCount));

            // Keep the same customer selected across a refresh, so recording a payment does not
            // bounce the user back to the top of the list.
            SelectedParty = parties.FirstOrDefault(p => p.Id == previous) ?? parties.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load customers");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadLedgerAsync()
    {
        Entries.Clear();

        if (SelectedParty is null)
        {
            LedgerSummary = null;
            RaiseSelectionChanged();
            return;
        }

        try
        {
            LedgerSummary = await _ledger.GetLedgerAsync(_session.CompanyId, SelectedParty.Id);

            if (LedgerSummary is not null)
            {
                // Newest first: the recent history is what anyone actually looks at.
                foreach (var entry in LedgerSummary.Entries.OrderByDescending(e => e.AtUtc))
                    Entries.Add(entry);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load the ledger for party {Id}", SelectedParty.Id);
        }

        RaiseSelectionChanged();
    }

    /// <summary>Records a collection against the selected customer's outstanding.</summary>
    public async Task<bool> RecordPaymentAsync(
        decimal amount, PaymentMode mode, string? reference, string? notes)
    {
        if (SelectedParty is null) return false;

        try
        {
            await _ledger.RecordPaymentAsync(
                _session.CompanyId, SelectedParty.Id, amount, mode, reference, notes,
                _session.User?.Id);

            await LoadAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not record payment for party {Id}", SelectedParty.Id);
            _dialogs.Error($"The payment could not be recorded.\n\n{ex.Message}");
            return false;
        }
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(SelectedMobile));
        OnPropertyChanged(nameof(SelectedType));
        OnPropertyChanged(nameof(SelectedOutstanding));
        OnPropertyChanged(nameof(SelectedBilled));
        OnPropertyChanged(nameof(SelectedPaid));
        OnPropertyChanged(nameof(SelectedHasDues));
        OnPropertyChanged(nameof(IsOverLimit));
        OnPropertyChanged(nameof(CreditLimitLabel));
    }
}
