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

    public const string PriceLevel1Name = "price.level.1";
    public const string PriceLevel2Name = "price.level.2";
    public const string PriceLevel3Name = "price.level.3";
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

    /// <summary>
    /// Owner-facing names for the three price columns. Deliberately neutral: the customer's
    /// price band is an internal matter and must never surface as a label on their bill.
    /// </summary>
    string PriceLevelName(PriceTier tier);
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

    public string PriceLevelName(PriceTier tier) => tier switch
    {
        PriceTier.Retail => Get(SettingKeys.PriceLevel1Name) is { Length: > 0 } a ? a : "Price Level 1",
        PriceTier.Wholesale => Get(SettingKeys.PriceLevel2Name) is { Length: > 0 } b ? b : "Price Level 2",
        _ => Get(SettingKeys.PriceLevel3Name) is { Length: > 0 } c ? c : "Price Level 3",
    };
}
