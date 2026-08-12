using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Serilog;

namespace FmcgErp.Desktop.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IAppSettings _settings;
    private readonly IPrintService _print;
    private readonly IDialogService _dialogs;
    private readonly ISessionService _session;

    private bool _loading;

    public SettingsViewModel(
        IAppSettings settings, IPrintService print, IDialogService dialogs, ISessionService session)
    {
        _settings = settings;
        _print = print;
        _dialogs = dialogs;
        _session = session;
    }

    public ObservableCollection<string> Printers { get; } = new();

    public IReadOnlyList<string> Formats { get; } =
        ["58 mm thermal", "80 mm thermal", "A4 invoice"];

    [ObservableProperty] private string _selectedFormat = "80 mm thermal";
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private int _copyCount = 1;
    [ObservableProperty] private bool _labelOfficeCopy = true;
    [ObservableProperty] private bool _autoPrintAfterPayment = true;
    [ObservableProperty] private bool _openCashDrawer;
    [ObservableProperty] private bool _scanIncrementsQuantity = true;

    public IReadOnlyList<string> InitialCursors { get; } =
        ["Barcode", "Product search", "Customer"];

    [ObservableProperty] private string _selectedInitialCursor = "Barcode";

    [ObservableProperty] private string _upiId = "";
    [ObservableProperty] private string _upiBusinessName = "";
    [ObservableProperty] private bool _printUpiQrByDefault;

    /// <summary>Monospace text of a sample receipt at the selected width.</summary>
    [ObservableProperty] private string _preview = "";

    [ObservableProperty] private string? _statusMessage;

    public bool IsThermal => SelectedFormat != "A4 invoice";

    /// <summary>
    /// True when the QR is switched on but there is no UPI ID for it to point at — otherwise the
    /// setting looks enabled while every bill silently prints without a code.
    /// </summary>
    public bool ShowsUpiIdMissingWarning =>
        PrintUpiQrByDefault && string.IsNullOrWhiteSpace(UpiId);

    public void Load()
    {
        _loading = true;
        try
        {
            Printers.Clear();
            foreach (var printer in _print.InstalledPrinters()) Printers.Add(printer);

            SelectedFormat = _settings.Format switch
            {
                PaperFormat.Thermal58 => "58 mm thermal",
                PaperFormat.A4 => "A4 invoice",
                _ => "80 mm thermal",
            };

            SelectedPrinter = _settings.ThermalPrinter;
            CopyCount = _settings.CopyCount;
            LabelOfficeCopy = _settings.LabelOfficeCopy;
            AutoPrintAfterPayment = _settings.AutoPrintAfterPayment;
            OpenCashDrawer = _settings.OpenCashDrawer;
            ScanIncrementsQuantity = _settings.ScanIncrementsQuantity;

            SelectedInitialCursor = _settings.InitialCursor switch
            {
                Services.InitialCursor.ProductSearch => "Product search",
                Services.InitialCursor.Customer => "Customer",
                _ => "Barcode",
            };
            UpiId = _settings.UpiId ?? "";
            UpiBusinessName = _settings.UpiBusinessName ?? "";
            PrintUpiQrByDefault = _settings.PrintUpiQrByDefault;
        }
        finally
        {
            _loading = false;
        }

        RefreshPreview();
    }

    // Each setting saves as it changes: there is no Save button to forget to press.
    partial void OnSelectedFormatChanged(string value)
    {
        Persist(SettingKeys.PaperFormat, value switch
        {
            "58 mm thermal" => "58",
            "A4 invoice" => "a4",
            _ => "80",
        });

        OnPropertyChanged(nameof(IsThermal));
        RefreshPreview();
    }

    partial void OnSelectedPrinterChanged(string? value) =>
        Persist(SettingKeys.ThermalPrinterName, value);

    partial void OnCopyCountChanged(int value) =>
        Persist(SettingKeys.CopyCount, Math.Clamp(value, 1, 5).ToString());

    partial void OnLabelOfficeCopyChanged(bool value) =>
        Persist(SettingKeys.LabelOfficeCopy, value ? "1" : "0");

    partial void OnAutoPrintAfterPaymentChanged(bool value) =>
        Persist(SettingKeys.AutoPrintAfterPayment, value ? "1" : "0");

    partial void OnOpenCashDrawerChanged(bool value) =>
        Persist(SettingKeys.OpenCashDrawer, value ? "1" : "0");

    partial void OnScanIncrementsQuantityChanged(bool value) =>
        Persist(SettingKeys.ScanIncrementsQuantity, value ? "1" : "0");

    partial void OnSelectedInitialCursorChanged(string value) =>
        Persist(SettingKeys.InitialCursor, value switch
        {
            "Product search" => "search",
            "Customer" => "customer",
            _ => "barcode",
        });

    partial void OnUpiIdChanged(string value)
    {
        Persist(SettingKeys.UpiId, value.Trim());
        OnPropertyChanged(nameof(ShowsUpiIdMissingWarning));
    }

    partial void OnUpiBusinessNameChanged(string value) =>
        Persist(SettingKeys.UpiBusinessName, value.Trim());

    partial void OnPrintUpiQrByDefaultChanged(bool value)
    {
        Persist(SettingKeys.PrintUpiQrByDefault, value ? "1" : "0");
        OnPropertyChanged(nameof(ShowsUpiIdMissingWarning));
    }

    private void Persist(string key, string? value)
    {
        if (_loading) return;

        _ = SaveAsync(key, value);
    }

    private async Task SaveAsync(string key, string? value)
    {
        try
        {
            await _settings.SetAsync(key, value);
            StatusMessage = "Saved";

            // Redraw once the value has actually landed in the settings cache. The preview reads
            // the saved settings, so refreshing before the write completes would render the old
            // value — turning the UPI QR on would appear to do nothing.
            RefreshPreview();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save setting {Key}", key);
            StatusMessage = "Could not save";
        }
    }

    /// <summary>
    /// Renders a made-up bill through the real receipt builder, so the preview is the exact
    /// character layout that would reach the paper — not an approximation, and never an A4 page.
    /// </summary>
    [RelayCommand]
    public void RefreshPreview()
    {
        if (!IsThermal)
        {
            Preview =
                "A4 invoices are generated as a PDF and opened in your PDF viewer,\r\n" +
                "where you can print them on any A4 printer.\r\n\r\n" +
                "Switch to 58 mm or 80 mm to preview the thermal receipt.";
            return;
        }

        var company = _session.Company ?? new Company { Name = "My Shop" };
        var format = SelectedFormat == "58 mm thermal"
            ? PaperFormat.Thermal58
            : PaperFormat.Thermal80;

        Preview = _print.PreviewText(company, SampleInvoice(), format);
    }

    [RelayCommand]
    private async Task TestPrintAsync()
    {
        try
        {
            var company = _session.Company;
            if (company is null) return;

            await _print.TestPrintAsync(company);
            StatusMessage = "Test print sent";
        }
        catch (Exception ex)
        {
            _dialogs.Warn(ex.Message, "Test print");
            StatusMessage = "Test print failed";
        }
    }

    /// <summary>
    /// A representative bill: a couple of ordinary lines plus a long name that wraps, part
    /// settled in cash.
    ///
    /// It deliberately leaves a balance outstanding. A fully paid sample would never show the
    /// balance line or the scan-to-pay QR — both of which only appear when money is still owed —
    /// so the owner could turn the QR on and see no change here at all.
    /// </summary>
    private static SalesInvoice SampleInvoice()
    {
        var invoice = new SalesInvoice
        {
            InvoiceNumber = "INV/2026-27/10254",
            InvoiceDateUtc = DateTime.UtcNow,
            CustomerName = "ABC Stores",
            GrandTotal = 630m,
            PaidAmount = 400m,
            BalanceAmount = 230m,
        };

        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 1, ProductName = "Lays 50g", Quantity = 10m,
            UnitPrice = 18m, LineTotal = 180m, UomCode = "PKT",
        });
        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 2, ProductName = "Parle-G Gold Biscuit 79g Family Pack",
            Quantity = 20m, UnitPrice = 10m, LineTotal = 200m, UomCode = "PKT",
        });
        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 3, ProductName = "Cadbury Dairy Milk", Quantity = 5m,
            UnitPrice = 50m, LineTotal = 250m, UomCode = "PCS",
        });

        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Cash, Amount = 400m });
        return invoice;
    }
}
