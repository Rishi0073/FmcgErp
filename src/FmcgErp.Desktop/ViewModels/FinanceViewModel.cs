using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Finance;
using FmcgErp.Core.Ledger;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

public enum FinanceTab
{
    ReceivePayment,
    Receipts,
    Vouchers,
    Summary,
    Audit,
}

/// <summary>
/// The money side of the shop: what customers owe, what has been collected, and the shop's own
/// income and expenses. Deliberately has no supplier or payable concept.
/// </summary>
public partial class FinanceViewModel : ObservableObject
{
    private readonly ICustomerLedgerService _ledger;
    private readonly IVoucherService _vouchers;
    private readonly IFinancialSummaryService _summary;
    private readonly ISessionService _session;
    private readonly IDialogService _dialogs;

    public FinanceViewModel(
        ICustomerLedgerService ledger,
        IVoucherService vouchers,
        IFinancialSummaryService summary,
        ISessionService session,
        IDialogService dialogs)
    {
        _ledger = ledger;
        _vouchers = vouchers;
        _summary = summary;
        _session = session;
        _dialogs = dialogs;
    }

    [ObservableProperty] private FinanceTab _tab = FinanceTab.ReceivePayment;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public bool IsReceivePayment => Tab == FinanceTab.ReceivePayment;
    public bool IsReceipts => Tab == FinanceTab.Receipts;
    public bool IsVouchers => Tab == FinanceTab.Vouchers;
    public bool IsSummary => Tab == FinanceTab.Summary;
    public bool IsAudit => Tab == FinanceTab.Audit;

    partial void OnTabChanged(FinanceTab value)
    {
        OnPropertyChanged(string.Empty);
        _ = LoadCurrentTabAsync();
    }

    [RelayCommand]
    private void ShowTab(FinanceTab tab) => Tab = tab;

    public async Task LoadAsync()
    {
        await LoadPartiesAsync();
        await LoadCurrentTabAsync();
    }

    private Task LoadCurrentTabAsync() => Tab switch
    {
        FinanceTab.Receipts => LoadReceiptsAsync(),
        FinanceTab.Vouchers => LoadVouchersAsync(),
        FinanceTab.Summary => LoadSummaryAsync(),
        FinanceTab.Audit => LoadAuditAsync(),
        _ => Task.CompletedTask,
    };

    // ───────────────────────── receive payment ─────────────────────────

    public ObservableCollection<LedgerParty> Parties { get; } = new();
    public ObservableCollection<OpenBill> OpenBills { get; } = new();

    [ObservableProperty] private string _partySearch = "";
    [ObservableProperty] private LedgerParty? _selectedParty;

    [ObservableProperty] private string _cashAmount = "";
    [ObservableProperty] private string _onlineAmount = "";
    [ObservableProperty] private string _reference = "";
    [ObservableProperty] private string _receiptNotes = "";

    partial void OnPartySearchChanged(string value) => _ = LoadPartiesAsync();

    partial void OnSelectedPartyChanged(LedgerParty? value)
    {
        OnPropertyChanged(nameof(HasSelectedParty));
        OnPropertyChanged(nameof(SelectedOutstanding));
        _ = LoadOpenBillsAsync();
    }

    public bool HasSelectedParty => SelectedParty is not null;
    public decimal SelectedOutstanding => SelectedParty?.Outstanding ?? 0m;

    public decimal ReceiptTotal => Parse(CashAmount) + Parse(OnlineAmount);

    partial void OnCashAmountChanged(string value) => RaiseReceiptTotals();
    partial void OnOnlineAmountChanged(string value) => RaiseReceiptTotals();

    private void RaiseReceiptTotals()
    {
        OnPropertyChanged(nameof(ReceiptTotal));
        OnPropertyChanged(nameof(RemainingAfterReceipt));
    }

    public decimal RemainingAfterReceipt => SelectedOutstanding - ReceiptTotal;

    /// <summary>Only customers are shown: this system has no supplier ledger.</summary>
    private async Task LoadPartiesAsync()
    {
        if (_session.CompanyId == 0) return;

        try
        {
            var previous = SelectedParty?.Id;
            var parties = await _ledger.GetPartiesAsync(
                _session.CompanyId, PartySearch, duesOnly: false);

            Parties.Clear();
            foreach (var p in parties) Parties.Add(p);

            SelectedParty = parties.FirstOrDefault(p => p.Id == previous);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load customers for Receive Payment");
        }
    }

    private async Task LoadOpenBillsAsync()
    {
        OpenBills.Clear();
        if (SelectedParty is null) return;

        try
        {
            var bills = await _ledger.GetOpenBillsAsync(_session.CompanyId, SelectedParty.Id);
            foreach (var b in bills) OpenBills.Add(b);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load open bills for party {Id}", SelectedParty.Id);
        }
    }

    /// <summary>Fills the cash box with everything owed, for the common "settles up" case.</summary>
    [RelayCommand]
    private void PayFullOutstanding()
    {
        if (SelectedParty is null) return;

        CashAmount = SelectedParty.Outstanding.ToString("0.##");
        OnlineAmount = "";
    }

    [RelayCommand]
    public async Task SaveReceiptAsync()
    {
        if (SelectedParty is null || IsBusy) return;

        var entry = new ReceiptEntry
        {
            Cash = Parse(CashAmount),
            Online = Parse(OnlineAmount),
            Reference = string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim(),
            Notes = string.IsNullOrWhiteSpace(ReceiptNotes) ? null : ReceiptNotes.Trim(),
        };

        IsBusy = true;
        try
        {
            var receipt = await _ledger.RecordReceiptAsync(
                _session.CompanyId, SelectedParty.Id, entry, _session.User?.Id);

            StatusMessage = $"{receipt.ReceiptNumber} — {receipt.Amount:N2} received. " +
                            $"{SelectedParty.Name} now owes {receipt.BalanceAfter:N2}.";

            CashAmount = "";
            OnlineAmount = "";
            Reference = "";
            ReceiptNotes = "";

            await LoadPartiesAsync();
            await LoadOpenBillsAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not record receipt");
            _dialogs.Error($"The payment could not be recorded.\n\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ───────────────────────── receipts ─────────────────────────

    public ObservableCollection<ReceiptRow> Receipts { get; } = new();

    public async Task LoadReceiptsAsync()
    {
        try
        {
            var rows = await _ledger.GetReceiptsAsync(_session.CompanyId, null);
            Receipts.Clear();
            foreach (var r in rows) Receipts.Add(r);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load receipts");
        }
    }

    public async Task ReverseReceiptAsync(ReceiptRow row, string reason)
    {
        try
        {
            await _ledger.ReverseReceiptAsync(
                _session.CompanyId, row.Id, reason, _session.User?.Id);

            StatusMessage = $"{row.ReceiptNumber} reversed. {row.PartyName} owes it again.";
            await LoadReceiptsAsync();
            await LoadPartiesAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not reverse receipt {Id}", row.Id);
            _dialogs.Error($"The receipt could not be reversed.\n\n{ex.Message}");
        }
    }

    // ───────────────────────── vouchers ─────────────────────────

    public ObservableCollection<VoucherRow> VoucherRows { get; } = new();

    public IReadOnlyList<string> ExpenseCategories =>
        _vouchers.SuggestedCategories(VoucherKind.Expense);

    public IReadOnlyList<string> IncomeCategories =>
        _vouchers.SuggestedCategories(VoucherKind.Income);

    public async Task LoadVouchersAsync()
    {
        try
        {
            var rows = await _vouchers.GetAsync(_session.CompanyId, null, null, null);
            VoucherRows.Clear();
            foreach (var r in rows) VoucherRows.Add(r);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load vouchers");
        }
    }

    public async Task<bool> AddVoucherAsync(VoucherEntry entry)
    {
        try
        {
            var voucher = await _vouchers.CreateAsync(
                _session.CompanyId, entry, _session.User?.Id);

            StatusMessage = $"{voucher.VoucherNumber} — {voucher.Category} {voucher.Amount:N2}.";
            await LoadVouchersAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save voucher");
            _dialogs.Error($"The voucher could not be saved.\n\n{ex.Message}");
            return false;
        }
    }

    public async Task ReverseVoucherAsync(VoucherRow row, string reason)
    {
        try
        {
            await _vouchers.ReverseAsync(_session.CompanyId, row.Id, reason, _session.User?.Id);
            StatusMessage = $"{row.VoucherNumber} reversed.";
            await LoadVouchersAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not reverse voucher {Id}", row.Id);
            _dialogs.Error($"The voucher could not be reversed.\n\n{ex.Message}");
        }
    }

    // ───────────────────────── summary ─────────────────────────

    [ObservableProperty] private FinancialSummary? _summaryData;
    [ObservableProperty] private DateTime _summaryFrom = DateTime.Today;
    [ObservableProperty] private DateTime _summaryTo = DateTime.Today;

    partial void OnSummaryFromChanged(DateTime value) => _ = LoadSummaryAsync();
    partial void OnSummaryToChanged(DateTime value) => _ = LoadSummaryAsync();

    [RelayCommand]
    private void SummaryToday()
    {
        SummaryFrom = DateTime.Today;
        SummaryTo = DateTime.Today;
    }

    [RelayCommand]
    private void SummaryYesterday()
    {
        var yesterday = DateTime.Today.AddDays(-1);
        SummaryFrom = yesterday;
        SummaryTo = yesterday;
    }

    [RelayCommand]
    private void SummaryThisWeek()
    {
        // Monday-start, which is how a shop talks about its week.
        var today = DateTime.Today;
        var since = ((int)today.DayOfWeek + 6) % 7;
        SummaryFrom = today.AddDays(-since);
        SummaryTo = today;
    }

    [RelayCommand]
    private void SummaryThisMonth()
    {
        var now = DateTime.Today;
        SummaryFrom = new DateTime(now.Year, now.Month, 1);
        SummaryTo = now;
    }

    public async Task LoadSummaryAsync()
    {
        if (_session.CompanyId == 0) return;

        try
        {
            SummaryData = await _summary.GetAsync(
                _session.CompanyId,
                DateOnly.FromDateTime(SummaryFrom),
                DateOnly.FromDateTime(SummaryTo));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load the financial summary");
        }
    }

    // ───────────────────────── audit ─────────────────────────

    public ObservableCollection<AuditRow> AuditRows { get; } = new();

    public async Task LoadAuditAsync()
    {
        try
        {
            var rows = await _summary.GetAuditTrailAsync(_session.CompanyId, null, null);
            AuditRows.Clear();
            foreach (var r in rows) AuditRows.Add(r);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load the audit trail");
        }
    }

    private static decimal Parse(string? text) =>
        decimal.TryParse(text, out var value) && value > 0m ? value : 0m;
}
