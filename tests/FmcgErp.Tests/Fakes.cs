using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using FmcgErp.Printing;

namespace FmcgErp.Tests;

/// <summary>Swallows print requests and records what was asked for.</summary>
public sealed class FakePrintService : IPrintService
{
    public List<string?> PrintedCopies { get; } = new();
    public int CopyBatches { get; private set; }

    /// <summary>What each print was told about the UPI QR, so a test can prove it was passed on.</summary>
    public List<bool?> QrRequests { get; } = new();

    public Task<bool> PrintAsync(Company company, SalesInvoice invoice, string? copyLabel = null,
        CancellationToken ct = default, bool? printUpiQr = null)
    {
        PrintedCopies.Add(copyLabel);
        QrRequests.Add(printUpiQr);
        return Task.FromResult(true);
    }

    public Task<bool> PrintCopiesAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default, bool? printUpiQr = null)
    {
        CopyBatches++;
        QrRequests.Add(printUpiQr);
        return Task.FromResult(true);
    }

    public Task<string> SavePdfAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default, bool? printUpiQr = null) => Task.FromResult("");

    public string PreviewText(Company company, SalesInvoice invoice, PaperFormat format,
        string? copyLabel = null, bool? printUpiQr = null) => "";

    public UpiQrDetails? BuildUpiQr(Company company, SalesInvoice invoice, bool? printUpiQr = null) =>
        null;

    public List<int> BatchSizes { get; } = new();

    public Task<bool> PrintBatchAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default)
    {
        BatchSizes.Add(invoices.Count);
        return Task.FromResult(true);
    }

    public Task<string> SaveBatchPdfAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default, string? fileName = null) => Task.FromResult("");

    public byte[] RenderBatchPdf(Company company, IReadOnlyList<SalesInvoice> invoices) => Array.Empty<byte>();

    public List<string> CreditNotes { get; } = new();

    public Task<bool> PrintCreditNoteAsync(Company company, SalesReturn salesReturn,
        CancellationToken ct = default)
    {
        CreditNotes.Add(salesReturn.ReturnNumber);
        return Task.FromResult(true);
    }

    public List<decimal> UpiSlips { get; } = new();

    public Task<bool> PrintUpiSlipAsync(Company company, UpiQrDetails qr,
        CancellationToken ct = default)
    {
        UpiSlips.Add(qr.Amount);
        return Task.FromResult(true);
    }

    public Task TestPrintAsync(Company company, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IReadOnlyList<string> InstalledPrinters() => Array.Empty<string>();
}

/// <summary>In-memory settings, so tests can flip behaviour without touching a database.</summary>
public sealed class FakeAppSettings : IAppSettings
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public Task LoadAsync(int companyId, CancellationToken ct = default) => Task.CompletedTask;

    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;

    public bool GetBool(string key, bool fallback = false) =>
        Get(key) switch { "1" => true, "0" => false, _ => fallback };

    public int GetInt(string key, int fallback) =>
        int.TryParse(Get(key), out var v) ? v : fallback;

    public Task SetAsync(string key, string? value, CancellationToken ct = default)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }

    public PaperFormat Format { get; set; } = PaperFormat.Thermal80;
    public string? ThermalPrinter { get; set; }
    public string? A4Printer { get; set; }
    public int CopyCount { get; set; } = 1;
    public bool LabelOfficeCopy { get; set; } = true;
    public bool AutoPrintAfterPayment { get; set; }
    public bool OpenCashDrawer { get; set; }
    public bool ScanIncrementsQuantity { get; set; } = true;
    public InitialCursor InitialCursor { get; set; } = InitialCursor.Barcode;
    public string PrintLanguageCode { get; set; } = "pos";
    public string? UpiId { get; set; }
    public string? UpiBusinessName { get; set; }
    public bool PrintUpiQrByDefault { get; set; }

    private readonly HashSet<int> _favorites = new();
    public IReadOnlySet<int> FavoriteProductIds => _favorites;

    public Task ToggleFavoriteProductAsync(int productId, CancellationToken ct = default)
    {
        if (!_favorites.Remove(productId)) _favorites.Add(productId);
        return Task.CompletedTask;
    }

    public string PriceLevelName(PriceTier tier) => $"Price Level {(int)tier}";
}

/// <summary>
/// Answers every prompt without a window. <see cref="ConfirmAnswer"/> decides destructive
/// actions, so a test can prove both the "yes" and the "cancel" path.
/// </summary>
public sealed class FakeDialogService : IDialogService
{
    public bool ConfirmAnswer { get; set; } = true;
    public List<string> Messages { get; } = new();

    public void Info(string message, string title = "") => Messages.Add(message);
    public void Warn(string message, string title = "") => Messages.Add(message);
    public void Error(string message, string title = "") => Messages.Add(message);

    public bool Confirm(string message, string title = "")
    {
        Messages.Add(message);
        return ConfirmAnswer;
    }
}
