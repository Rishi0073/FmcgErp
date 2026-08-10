using System.Diagnostics;
using System.IO;
using FmcgErp.Data;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Serilog;

namespace FmcgErp.Desktop.Services;

public interface IPrintService
{
    /// <summary>
    /// Prints a bill in the configured format. Returns false when nothing could be printed
    /// because no printer is set, so the caller can fall back to a PDF.
    /// </summary>
    Task<bool> PrintAsync(Company company, SalesInvoice invoice, string? copyLabel = null,
        CancellationToken ct = default);

    /// <summary>Prints the configured number of copies, labelling the second if asked to.</summary>
    Task<bool> PrintCopiesAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default);

    Task<string> SavePdfAsync(Company company, SalesInvoice invoice, CancellationToken ct = default);

    /// <summary>Character-exact text of the thermal receipt, for the on-screen preview.</summary>
    string PreviewText(Company company, SalesInvoice invoice, PaperFormat format,
        string? copyLabel = null);

    /// <summary>Sends a short alignment slip so the roll width can be checked.</summary>
    Task TestPrintAsync(Company company, CancellationToken ct = default);

    IReadOnlyList<string> InstalledPrinters();
}

public class PrintService : IPrintService
{
    private readonly IAppSettings _settings;
    private readonly IInvoicePdfService _pdf;

    public PrintService(IAppSettings settings, IInvoicePdfService pdf)
    {
        _settings = settings;
        _pdf = pdf;
    }

    public async Task<bool> PrintAsync(Company company, SalesInvoice invoice,
        string? copyLabel = null, CancellationToken ct = default)
    {
        if (_settings.Format == PaperFormat.A4)
        {
            // A4 goes out as a PDF and is opened in the system viewer. Rendering a PDF straight
            // to a Windows queue needs a print engine this app deliberately does not carry.
            var path = await SavePdfAsync(company, invoice, ct);
            OpenInShell(path);
            return true;
        }

        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var paper = _settings.Format == PaperFormat.Thermal58
            ? ThermalPaper.Mm58
            : ThermalPaper.Mm80;

        var bytes = ThermalReceiptBuilder.Build(
            company, invoice, paper, _settings.OpenCashDrawer, copyLabel);

        // The spooler call blocks, so keep it off the UI thread — a jammed printer must never
        // freeze the till.
        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed {Invoice} to {Printer} ({Paper}mm) {Copy}",
            invoice.InvoiceNumber, printer, (int)paper, copyLabel ?? "customer copy");
        return true;
    }

    public async Task<bool> PrintCopiesAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default)
    {
        var copies = _settings.CopyCount;
        var printedSomething = false;

        for (var i = 0; i < copies; i++)
        {
            // Only the second copy is marked, and only if the owner wants it marked; further
            // copies are unlabelled duplicates.
            var label = i == 1 && _settings.LabelOfficeCopy ? "Office Copy" : null;

            if (await PrintAsync(company, invoice, label, ct)) printedSomething = true;
            else return false;
        }

        return printedSomething;
    }

    public async Task<string> SavePdfAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default)
    {
        var folder = _settings.Get(SettingKeys.PdfFolder);
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(DbPaths.DataDirectory, "Invoices");

        return await Task.Run(() => _pdf.SaveToFile(company, invoice, folder), ct);
    }

    public string PreviewText(Company company, SalesInvoice invoice, PaperFormat format,
        string? copyLabel = null)
    {
        var paper = format == PaperFormat.Thermal58 ? ThermalPaper.Mm58 : ThermalPaper.Mm80;
        return ThermalReceiptBuilder.Preview(company, invoice, paper, copyLabel);
    }

    public async Task TestPrintAsync(Company company, CancellationToken ct = default)
    {
        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer))
            throw new InvalidOperationException("Choose a thermal printer first.");

        var paper = _settings.Format == PaperFormat.Thermal58
            ? ThermalPaper.Mm58
            : ThermalPaper.Mm80;

        var b = new ThermalReceiptBuilder(paper);
        b.Initialize();
        b.Center();
        b.Bold(true);
        b.Line("TEST PRINT");
        b.Bold(false);
        b.Line(company.Name);
        b.Left();
        b.Divider();
        b.Line($"Paper : {(int)paper} mm");
        b.Line($"Width : {b.Width} characters");
        b.Line($"Time  : {DateTime.Now:dd/MM/yyyy HH:mm}");
        b.Divider();
        // A full-width ruler: if this wraps, the paper width setting is wrong.
        b.Line(new string('*', b.Width));
        b.Line("1234567890" + new string('.', Math.Max(0, b.Width - 10)));
        b.Divider();
        b.Center();
        b.Line("If the lines above fit exactly,");
        b.Line("the paper size is correct.");
        b.Feed(2);
        b.Cut();

        await Task.Run(() => RawPrinter.Send(printer, b.ToArray()), ct);
        Log.Information("Test print sent to {Printer}", printer);
    }

    public IReadOnlyList<string> InstalledPrinters()
    {
        try
        {
            return RawPrinter.InstalledPrinters();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not enumerate printers");
            return Array.Empty<string>();
        }
    }

    private static void OpenInShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open {Path}", path);
        }
    }
}
