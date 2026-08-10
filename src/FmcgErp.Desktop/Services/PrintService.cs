using System.IO;
using FmcgErp.Data;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace FmcgErp.Desktop.Services;

public static class SettingKeys
{
    public const string ThermalPrinterName = "print.thermal.printer";
    public const string ThermalPaperWidth = "print.thermal.paper";
    public const string OpenCashDrawer = "print.thermal.cashdrawer";
    public const string PdfFolder = "print.pdf.folder";
}

public interface IPrintService
{
    /// <summary>Sends the bill to the configured thermal printer. Returns false if none is set.</summary>
    Task<bool> PrintThermalAsync(Company company, SalesInvoice invoice, string? copyLabel = null,
        CancellationToken ct = default);

    Task<string> SavePdfAsync(Company company, SalesInvoice invoice, CancellationToken ct = default);

    Task<string?> GetSettingAsync(int companyId, string key, CancellationToken ct = default);
    Task SetSettingAsync(int companyId, string key, string? value, CancellationToken ct = default);
}

public class PrintService : IPrintService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IInvoicePdfService _pdf;

    public PrintService(IDbContextFactory<AppDbContext> dbFactory, IInvoicePdfService pdf)
    {
        _dbFactory = dbFactory;
        _pdf = pdf;
    }

    public async Task<bool> PrintThermalAsync(Company company, SalesInvoice invoice,
        string? copyLabel = null, CancellationToken ct = default)
    {
        var printer = await GetSettingAsync(company.Id, SettingKeys.ThermalPrinterName, ct);
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var widthSetting = await GetSettingAsync(company.Id, SettingKeys.ThermalPaperWidth, ct);
        var paper = widthSetting == "58" ? ThermalPaper.Mm58 : ThermalPaper.Mm80;

        var drawerSetting = await GetSettingAsync(company.Id, SettingKeys.OpenCashDrawer, ct);
        var openDrawer = drawerSetting == "1";

        var bytes = ThermalReceiptBuilder.Build(company, invoice, paper, openDrawer, copyLabel);

        // The spooler call blocks, so keep it off the UI thread — a jammed printer must not
        // freeze the till.
        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed {Invoice} to {Printer} ({Paper}mm) {Copy}",
            invoice.InvoiceNumber, printer, (int)paper, copyLabel ?? "single copy");
        return true;
    }

    public async Task<string> SavePdfAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default)
    {
        var folder = await GetSettingAsync(company.Id, SettingKeys.PdfFolder, ct);
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(DbPaths.DataDirectory, "Invoices");

        return await Task.Run(() => _pdf.SaveToFile(company, invoice, folder), ct);
    }

    public async Task<string?> GetSettingAsync(int companyId, string key,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.AppSettings
            .Where(s => s.CompanyId == companyId && s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);
    }

    public async Task SetSettingAsync(int companyId, string key, string? value,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var existing = await db.AppSettings
            .FirstOrDefaultAsync(s => s.CompanyId == companyId && s.Key == key, ct);

        if (existing is null)
            db.AppSettings.Add(new AppSetting { CompanyId = companyId, Key = key, Value = value });
        else
            existing.Value = value;

        await db.SaveChangesAsync(ct);
    }
}
