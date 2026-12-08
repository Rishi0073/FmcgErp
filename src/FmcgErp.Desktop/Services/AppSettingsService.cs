using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;


namespace FmcgErp.Desktop.Services;

public static class SettingKeys
{
    public const string ThermalPrinterName = "print.thermal.printer";
    public const string A4PrinterName = "print.a4.printer";
    public const string PaperFormat = "print.format";          // 58 | 80 | a4
    public const string OpenCashDrawer = "print.cashdrawer";
    public const string CopyCount = "print.copies";
    public const string LabelOfficeCopy = "print.labelofficecopy";
    public const string AutoPrintAfterPayment = "print.autoprint";
    public const string PdfFolder = "print.pdf.folder";

    /// <summary>Repeat scans of the same item bump the quantity instead of adding a row.</summary>
    public const string ScanIncrementsQuantity = "scan.increment";


    /// <summary>Where the cursor lands when a new bill opens: barcode | search | customer.</summary>
    public const string InitialCursor = "billing.initialcursor";

    public const string UpiId = "payments.upi.id";
    public const string UpiBusinessName = "payments.upi.businessname";

    /// <summary>Whether the "Print UPI QR" tick starts on for each bill.</summary>
    public const string PrintUpiQrByDefault = "payments.upi.printqr";

    /// <summary>Comma-separated product ids starred for the Visual Quick Billing grid.</summary>
    public const string FavoriteProducts = "billing.visual.favorites";
    public const string DisplayLanguage = "ui.display.language";
    public const string PrintLanguage = "print.language";  // pos | en | ta | hi

    /// <summary>Order Chat AI: OpenAI-compatible base URL, key and model name.</summary>
    public const string AiEndpoint = "ai.endpoint";
    public const string AiApiKey = "ai.apikey";
    public const string AiModel = "ai.model";
}

/// <summary>Where the cursor starts on a new bill.</summary>
public enum InitialCursor
{
    /// <summary>The scan box — the counter default, so a scanner works without a click.</summary>
    Barcode,

    /// <summary>The same box, but the shop thinks of it as typing rather than scanning.</summary>
    ProductSearch,

    /// <summary>The customer picker, for a shop that names the buyer before ringing anything up.</summary>
    Customer,
}

public enum PaperFormat
{
    Thermal58,
    Thermal80,
    A4,
}

/// <summary>
/// Typed access to the AppSettings table, cached in memory.
///
/// Settings are read on nearly every bill (paper size, copy count, scan behaviour), and a
/// database round-trip per scan would be felt at the counter — so the whole set is loaded once
/// and kept, with writes updating both the row and the cache.
/// </summary>
public interface IAppSettings
{
    Task LoadAsync(int companyId, CancellationToken ct = default);

    string? Get(string key);
    bool GetBool(string key, bool fallback = false);
    int GetInt(string key, int fallback);

    Task SetAsync(string key, string? value, CancellationToken ct = default);

    PaperFormat Format { get; }
    string? ThermalPrinter { get; }
    string? A4Printer { get; }
    int CopyCount { get; }
    bool LabelOfficeCopy { get; }
    bool AutoPrintAfterPayment { get; }
    bool OpenCashDrawer { get; }
    bool ScanIncrementsQuantity { get; }
    InitialCursor InitialCursor { get; }

    /// <summary>The shop's VPA (e.g. "shop@bank"). Null until the owner sets it in Settings.</summary>
    string? UpiId { get; }

    /// <summary>Payee name shown in the customer's UPI app. Falls back to the company name.</summary>
    string? UpiBusinessName { get; }

    bool PrintUpiQrByDefault { get; }

    /// <summary>Language for printed receipts and invoices. "pos" means follow the UI language.</summary>
    string PrintLanguageCode { get; }

    IReadOnlySet<int> FavoriteProductIds { get; }
    Task ToggleFavoriteProductAsync(int productId, CancellationToken ct = default);
}

public class AppSettingsService : IAppSettings
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly Dictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);

    private int _companyId;

    public AppSettingsService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task LoadAsync(int companyId, CancellationToken ct = default)
    {
        _companyId = companyId;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var rows = await db.AppSettings
            .AsNoTracking()
            .Where(s => s.CompanyId == companyId)
            .ToListAsync(ct);

        _cache.Clear();
        foreach (var row in rows) _cache[row.Key] = row.Value;
    }

    public string? Get(string key) => _cache.TryGetValue(key, out var value) ? value : null;

    public bool GetBool(string key, bool fallback = false) =>
        Get(key) switch
        {
            "1" or "true" or "True" => true,
            "0" or "false" or "False" => false,
            _ => fallback,
        };

    public int GetInt(string key, int fallback) =>
        int.TryParse(Get(key), out var value) ? value : fallback;

    public async Task SetAsync(string key, string? value, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var existing = await db.AppSettings
            .FirstOrDefaultAsync(s => s.CompanyId == _companyId && s.Key == key, ct);

        if (existing is null)
            db.AppSettings.Add(new AppSetting { CompanyId = _companyId, Key = key, Value = value });
        else
            existing.Value = value;

        await db.SaveChangesAsync(ct);
        _cache[key] = value;
    }

    public PaperFormat Format => Get(SettingKeys.PaperFormat) switch
    {
        "58" => PaperFormat.Thermal58,
        "a4" => PaperFormat.A4,
        _ => PaperFormat.Thermal80,
    };

    public string? ThermalPrinter => Get(SettingKeys.ThermalPrinterName);
    public string? A4Printer => Get(SettingKeys.A4PrinterName);

    // Clamped: a mis-typed copy count must not tie up the printer for a hundred receipts.
    public int CopyCount => Math.Clamp(GetInt(SettingKeys.CopyCount, 1), 1, 5);

    public bool LabelOfficeCopy => GetBool(SettingKeys.LabelOfficeCopy, true);
    public bool AutoPrintAfterPayment => GetBool(SettingKeys.AutoPrintAfterPayment, true);
    public bool OpenCashDrawer => GetBool(SettingKeys.OpenCashDrawer);
    public bool ScanIncrementsQuantity => GetBool(SettingKeys.ScanIncrementsQuantity, true);

    // Barcode by default: the scanner has to work the moment a bill opens, with no click.
    public InitialCursor InitialCursor => Get(SettingKeys.InitialCursor) switch
    {
        "search" => InitialCursor.ProductSearch,
        "customer" => InitialCursor.Customer,
        _ => InitialCursor.Barcode,
    };

    public string? UpiId => Get(SettingKeys.UpiId);
    public string? UpiBusinessName => Get(SettingKeys.UpiBusinessName);

    // Off unless asked for: a shop with no UPI ID set up must not start printing empty QR blocks.
    public bool PrintUpiQrByDefault => GetBool(SettingKeys.PrintUpiQrByDefault);

    public string PrintLanguageCode => Get(SettingKeys.PrintLanguage) ?? "pos";

    public IReadOnlySet<int> FavoriteProductIds => (Get(SettingKeys.FavoriteProducts) ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(s => int.TryParse(s, out var n) ? n : 0)
        .Where(n => n > 0)
        .ToHashSet();

    public async Task ToggleFavoriteProductAsync(int productId, CancellationToken ct = default)
    {
        var set = new HashSet<int>(FavoriteProductIds);
        if (!set.Remove(productId)) set.Add(productId);

        await SetAsync(SettingKeys.FavoriteProducts, string.Join(',', set), ct);
    }
}
