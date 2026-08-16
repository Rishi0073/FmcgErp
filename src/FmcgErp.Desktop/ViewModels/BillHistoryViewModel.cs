using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Billing;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

/// <summary>Which date range chip is active on the Bill History screen.</summary>
public enum BillDateFilter
{
    All,
    Today,
    Yesterday,
    ThisWeek,
    ThisMonth,
    Custom,
}

public partial class BillHistoryViewModel : ObservableObject
{
    private readonly IBillHistoryService _history;
    private readonly ISessionService _session;

    public BillHistoryViewModel(IBillHistoryService history, ISessionService session)
    {
        _history = history;
        _session = session;
    }

    public ObservableCollection<BillHistoryRow> Rows { get; } = new();

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private BillDateFilter _dateFilter = BillDateFilter.All;
    [ObservableProperty] private DateOnly? _customFrom;
    [ObservableProperty] private DateOnly? _customTo;

    /// <summary>Toggles between normal history and the restricted Deleted Bill Audit list.</summary>
    [ObservableProperty] private bool _showDeleted;

    [ObservableProperty] private bool _isBusy;

    /// <summary>Only an Owner or Admin may even see that a deleted-bill audit exists.</summary>
    public bool CanManageBills => _session.Can(UserRole.Admin);

    public UserRole ActingRole => _session.User?.Role ?? UserRole.Cashier;
    public int? ActingUserId => _session.User?.Id;
    public int CompanyId => _session.CompanyId;

    partial void OnSearchChanged(string value) => _ = LoadAsync();
    partial void OnDateFilterChanged(BillDateFilter value) => _ = LoadAsync();
    partial void OnCustomFromChanged(DateOnly? value) => _ = LoadAsync();
    partial void OnCustomToChanged(DateOnly? value) => _ = LoadAsync();
    partial void OnShowDeletedChanged(bool value) => _ = LoadAsync();

    private (DateOnly? From, DateOnly? To) ResolveDateRange()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);

        return DateFilter switch
        {
            BillDateFilter.Today => (today, today),
            BillDateFilter.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
            // Monday start, matching how a shopkeeper thinks of "this week".
            BillDateFilter.ThisWeek => (today.AddDays(-(int)today.DayOfWeek + (today.DayOfWeek == DayOfWeek.Sunday ? -6 : 1)), today),
            BillDateFilter.ThisMonth => (new DateOnly(today.Year, today.Month, 1), today),
            BillDateFilter.Custom => (CustomFrom, CustomTo),
            _ => (null, null),
        };
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (CompanyId == 0) return;
        if (ShowDeleted && !CanManageBills)
        {
            ShowDeleted = false;
            return;
        }

        IsBusy = true;
        try
        {
            var (from, to) = ResolveDateRange();
            var filter = new BillHistoryFilter(
                string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(), from, to);

            var rows = await _history.SearchAsync(CompanyId, filter, ShowDeleted);

            Rows.Clear();
            foreach (var row in rows) Rows.Add(row);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load bill history");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
