using System.Collections.ObjectModel;
using System.IO;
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
    private readonly IPrintService? _print;

    public BillHistoryViewModel(
        IBillHistoryService history,
        ISessionService session,
        IPrintService? print = null)
    {
        _history = history;
        _session = session;
        _print = print;
    }

    public ObservableCollection<BillHistoryRow> Rows { get; } = new();

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private BillDateFilter _dateFilter = BillDateFilter.All;
    [ObservableProperty] private DateOnly? _customFrom;
    [ObservableProperty] private DateOnly? _customTo;

    /// <summary>Toggles between normal history and the restricted Deleted Bill Audit list.</summary>
    [ObservableProperty] private bool _showDeleted;

    [ObservableProperty] private bool _isBusy;

    /// <summary>Currently highlighted row in the bills grid for instant short bill preview.</summary>
    [ObservableProperty] private BillHistoryRow? _selectedRow;

    /// <summary>Detailed invoice corresponding to the selected row, loaded for short bill view.</summary>
    [ObservableProperty] private SalesInvoice? _selectedInvoice;

    [ObservableProperty] private bool _isLoadingDetail;
    [ObservableProperty] private bool _isShortPreviewOpen = true;
    [ObservableProperty] private bool _isReceiptMode;
    [ObservableProperty] private string _receiptSlipText = "";

    public bool HasSelectedInvoice => SelectedInvoice is not null;
    public string ShortPreviewButtonLabel => IsShortPreviewOpen ? "📑 Hide Short Bill" : "📑 Show Short Bill";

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
    partial void OnIsShortPreviewOpenChanged(bool value) => OnPropertyChanged(nameof(ShortPreviewButtonLabel));
    partial void OnSelectedInvoiceChanged(SalesInvoice? value) => OnPropertyChanged(nameof(HasSelectedInvoice));

    async partial void OnSelectedRowChanged(BillHistoryRow? value)
    {
        if (value is null)
        {
            SelectedInvoice = null;
            ReceiptSlipText = "";
            return;
        }

        IsLoadingDetail = true;
        try
        {
            var invoice = await _history.GetDetailAsync(CompanyId, value.Id);
            SelectedInvoice = invoice;

            if (invoice != null && _print != null && _session.Company != null)
            {
                ReceiptSlipText = _print.PreviewText(_session.Company, invoice, PaperFormat.Thermal80);
            }
            else
            {
                ReceiptSlipText = "";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load short bill detail for {Id}", value.Id);
            SelectedInvoice = null;
            ReceiptSlipText = "";
        }
        finally
        {
            IsLoadingDetail = false;
        }
    }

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

            if (SelectedRow == null && Rows.Count > 0)
            {
                SelectedRow = Rows[0];
            }
            else if (SelectedRow != null && !Rows.Any(r => r.Id == SelectedRow.Id))
            {
                SelectedRow = Rows.FirstOrDefault();
            }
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

    [RelayCommand]
    public void ToggleShortPreview() => IsShortPreviewOpen = !IsShortPreviewOpen;

    [RelayCommand]
    public void ToggleViewMode() => IsReceiptMode = !IsReceiptMode;

    [RelayCommand]
    public async Task ReprintAsync()
    {
        if (SelectedInvoice is null || _print is null || _session.Company is null) return;
        await _print.PrintCopiesAsync(_session.Company, SelectedInvoice);
    }

    public string BuildShortSummaryText()
    {
        if (SelectedInvoice is null) return "";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Bill #{SelectedInvoice.InvoiceNumber} - {SelectedInvoice.InvoiceDateUtc.ToLocalTime():dd/MM/yyyy hh:mm tt}");
        sb.AppendLine($"Customer: {SelectedInvoice.CustomerName}");
        sb.AppendLine("Items:");
        int idx = 1;
        foreach (var line in SelectedInvoice.Lines)
        {
            sb.AppendLine($"  {idx++}. {line.ProductName} - {line.Quantity} {line.UomCode} × ₹{line.UnitPrice:N2} = ₹{line.LineTotal:N2}");
        }
        sb.AppendLine($"Total: ₹{SelectedInvoice.GrandTotal:N2}");
        return sb.ToString();
    }

    /// <summary>
    /// Returns the single calendar day corresponding to the user's active filter selection,
    /// defaulting to Today if multiple days or all days are selected.
    /// </summary>
    public DateOnly ResolveActiveDate()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        return DateFilter switch
        {
            BillDateFilter.Yesterday => today.AddDays(-1),
            BillDateFilter.Custom when CustomFrom.HasValue => CustomFrom.Value,
            _ => today,
        };
    }

    /// <summary>
    /// Loads all completed invoices for the specified day and exports them as a single combined PDF.
    /// Returns the absolute path of the generated PDF, or null if no bills were found or company/print is missing.
    /// </summary>
    public async Task<string?> ExportDayPdfAsync(DateOnly date, CancellationToken ct = default)
    {
        if (CompanyId == 0 || _session.Company is null || _print is null) return null;

        var invoices = await _history.GetDayInvoicesAsync(CompanyId, date, ct);
        if (invoices.Count == 0) return null;

        var cleanName = string.Join("_", _session.Company.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        var fileName = $"Bills_{cleanName}_{date:yyyy-MM-dd}.pdf";
        return await _print.SaveBatchPdfAsync(_session.Company, invoices, ct, fileName);
    }
}
