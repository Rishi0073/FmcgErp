using System.Diagnostics;
using System.IO;
using FmcgErp.Data;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Serilog;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.Services;

namespace FmcgErp.Desktop.Services;

public interface IPrintService
{
    /// <summary>
    /// Prints a bill in the configured format. Returns false when nothing could be printed
    /// because no printer is set, so the caller can fall back to a PDF.
    /// </summary>
    Task<bool> PrintAsync(Company company, SalesInvoice invoice, string? copyLabel = null,
        CancellationToken ct = default, bool? printUpiQr = null);

    /// <summary>Prints the configured number of copies, labelling the second if asked to.</summary>
    Task<bool> PrintCopiesAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default, bool? printUpiQr = null);

    Task<string> SavePdfAsync(Company company, SalesInvoice invoice, CancellationToken ct = default,
        bool? printUpiQr = null);

    /// <summary>Character-exact text of the thermal receipt, for the on-screen preview.</summary>
    string PreviewText(Company company, SalesInvoice invoice, PaperFormat format,
        string? copyLabel = null, bool? printUpiQr = null);

    /// <summary>
    /// The scan-to-pay block for a bill, or null when one should not be printed — nothing still
    /// owed, no UPI ID configured, or the cashier unticked it.
    /// </summary>
    UpiQrDetails? BuildUpiQr(Company company, SalesInvoice invoice, bool? printUpiQr = null);

    /// <summary>
    /// Prints many bills with one action: a single combined PDF on A4 (so one print dialog for the
    /// whole stack), or one job to the roll printer with a cut between bills. Returns false when
    /// nothing could be printed because no roll printer is set.
    /// </summary>
    Task<bool> PrintBatchAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default);

    /// <summary>The same batch as one PDF on disk, returning its path.</summary>
    Task<string> SaveBatchPdfAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default, string? fileName = null);

    /// <summary>Returns the raw PDF bytes of the batch for saving or streaming.</summary>
    byte[] RenderBatchPdf(Company company, IReadOnlyList<SalesInvoice> invoices);

    /// <summary>Prints the credit note for goods brought back.</summary>
    Task<bool> PrintCreditNoteAsync(Company company, SalesReturn salesReturn,
        CancellationToken ct = default);

    /// <summary>
    /// Prints a standalone "Scan to Pay" slip — before any bill exists to save. Only ever a
    /// thermal print: there is no bill to lay out as an A4 page yet.
    /// </summary>
    Task<bool> PrintUpiSlipAsync(Company company, UpiQrDetails qr, CancellationToken ct = default);

    /// <summary>Sends a short alignment slip so the roll width can be checked.</summary>
    Task TestPrintAsync(Company company, CancellationToken ct = default);

    IReadOnlyList<string> InstalledPrinters();
}

public class PrintService : IPrintService
{
    private readonly IAppSettings _settings;
    private readonly IInvoicePdfService _pdf;
    private readonly IReceiptTextRaster? _textRaster;

    public PrintService(IAppSettings settings, IInvoicePdfService pdf,
        IReceiptTextRaster? textRaster = null)
    {
        _settings = settings;
        _pdf = pdf;

        // Without this the thermal printer prints '?' for every Hindi or Tamil character, because
        // no ESC/POS code page contains those scripts.
        _textRaster = textRaster ?? new ReceiptTextRaster();
    }

    /// <summary>
    /// Which language a document prints in: the bill's own recorded language first, then the shop's
    /// setting, and failing both — or for the "follow the counter" setting — whatever language the
    /// screen is in right now.
    ///
    /// The bill comes first because the language is part of the document, like its prices and tax
    /// rates. A reprint months later has to come out in the language the customer was actually
    /// handed, not in whatever the shop has switched to since.
    /// </summary>
    private string LanguageFor(SalesInvoice? invoice) =>
        Tr.ResolveCode(invoice?.PrintLanguageCode ?? _settings.PrintLanguageCode);

    private static Func<string, string> GetLoc(string languageCode) =>
        key => Tr.GetForLanguage(key, languageCode);

    /// <summary>
    /// What the QR should ask the customer to send — never the bill total when part of it was
    /// settled another way, which would invite paying twice.
    ///
    /// Anything still outstanding comes first. Failing that, the Online/UPI figure the cashier
    /// entered is what the customer is expected to transfer: typing it records the tender, but
    /// the money only actually arrives once they scan and send it. A bill settled entirely in
    /// cash needs no code at all.
    /// </summary>
    public static decimal UpiQrAmount(SalesInvoice invoice)
    {
        if (invoice.BalanceAmount > 0m) return invoice.BalanceAmount;

        return invoice.Payments
            .Where(p => p.Mode == PaymentMode.Upi)
            .Sum(p => p.Amount);
    }

    /// <summary>
    /// The scan-to-pay block for a bill, or null when one should not be printed.
    /// </summary>
    public UpiQrDetails? BuildUpiQr(Company company, SalesInvoice invoice, bool? printUpiQr = null)
    {
        if (!(printUpiQr ?? _settings.PrintUpiQrByDefault)) return null;

        var upiId = _settings.UpiId?.Trim();
        if (string.IsNullOrWhiteSpace(upiId)) return null;

        var amount = UpiQrAmount(invoice);
        if (amount <= 0m) return null;

        var payee = string.IsNullOrWhiteSpace(_settings.UpiBusinessName)
            ? company.Name
            : _settings.UpiBusinessName!;

        // Just the running serial, not the full "INV/2026-27/00042". Every character in the note
        // grows the QR, and on a 58 mm roll that is the difference between a symbol a phone
        // reads first time and one it does not.
        var slash = invoice.InvoiceNumber.LastIndexOf('/');
        var serial = slash >= 0
            ? invoice.InvoiceNumber[(slash + 1)..].TrimStart('0')
            : invoice.InvoiceNumber;

        return new UpiQrDetails(upiId, payee, amount, $"Bill {serial}");
    }

    public async Task<bool> PrintAsync(Company company, SalesInvoice invoice,
        string? copyLabel = null, CancellationToken ct = default, bool? printUpiQr = null)
    {
        if (_settings.Format == PaperFormat.A4)
        {
            // A4 goes out as a PDF and is opened in the system viewer. Rendering a PDF straight
            // to a Windows queue needs a print engine this app deliberately does not carry.
            var path = await SavePdfAsync(company, invoice, ct, printUpiQr);
            OpenInShell(path);
            return true;
        }

        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var paper = _settings.Format == PaperFormat.Thermal58
            ? ThermalPaper.Mm58
            : ThermalPaper.Mm80;

        var lang = LanguageFor(invoice);

        var bytes = ThermalReceiptBuilder.Build(
            company, invoice, paper, _settings.OpenCashDrawer, copyLabel,
            BuildUpiQr(company, invoice, printUpiQr), GetLoc(lang), lang, _textRaster);

        // The spooler call blocks, so keep it off the UI thread — a jammed printer must never
        // freeze the till.
        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed {Invoice} to {Printer} ({Paper}mm) {Copy}",
            invoice.InvoiceNumber, printer, (int)paper, copyLabel ?? "customer copy");
        return true;
    }

    public async Task<bool> PrintBatchAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default)
    {
        if (invoices.Count == 0) return false;

        if (_settings.Format == PaperFormat.A4)
        {
            var path = await SaveBatchPdfAsync(company, invoices, ct);
            OpenInShell(path);
            return true;
        }

        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var paper = _settings.Format == PaperFormat.Thermal58 ? ThermalPaper.Mm58 : ThermalPaper.Mm80;

        // Built before any await: resolving "follow the counter" is a question only the UI thread
        // can answer. The drawer stays shut — a stack of bills is not a sale at the till.
        var bytes = invoices.SelectMany(invoice =>
        {
            var lang = LanguageFor(invoice);
            return ThermalReceiptBuilder.Build(
                company, invoice, paper, false, null,
                BuildUpiQr(company, invoice), GetLoc(lang), lang, _textRaster);
        }).ToArray();

        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed {Count} bills in one job to {Printer} ({Paper}mm)",
            invoices.Count, printer, (int)paper);
        return true;
    }

    public async Task<string> SaveBatchPdfAsync(Company company, IReadOnlyList<SalesInvoice> invoices,
        CancellationToken ct = default, string? fileName = null)
    {
        var folder = _settings.Get(SettingKeys.PdfFolder);
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(DbPaths.DataDirectory, "Invoices");

        var items = invoices.Select(invoice =>
        {
            var lang = LanguageFor(invoice);
            return new InvoicePrintItem(invoice, BuildUpiQr(company, invoice), GetLoc(lang), lang);
        }).ToList();

        return await Task.Run(() => _pdf.SaveBatchToFile(company, items, folder, fileName), ct);
    }

    public byte[] RenderBatchPdf(Company company, IReadOnlyList<SalesInvoice> invoices)
    {
        var items = invoices.Select(invoice =>
        {
            var lang = LanguageFor(invoice);
            return new InvoicePrintItem(invoice, BuildUpiQr(company, invoice), GetLoc(lang), lang);
        }).ToList();

        return _pdf.RenderBatch(company, items);
    }


    public async Task<bool> PrintCreditNoteAsync(Company company, SalesReturn salesReturn,
        CancellationToken ct = default)
    {
        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var paper = _settings.Format == PaperFormat.Thermal58
            ? ThermalPaper.Mm58
            : ThermalPaper.Mm80;

        // The drawer opens for a cash refund, since that is money coming out of it.
        var openDrawer = _settings.OpenCashDrawer
                         && salesReturn.Settlement == ReturnSettlement.RefundCash;

        // A credit note is not a bill and carries no language of its own, so it follows the shop's
        // setting — it is being written now, not reprinted.
        var lang = LanguageFor(null);

        var bytes = ThermalReceiptBuilder.BuildCreditNote(
            company, salesReturn, paper, GetLoc(lang), openDrawer, lang, _textRaster);
        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed credit note {Number} against {Invoice}",
            salesReturn.ReturnNumber, salesReturn.InvoiceNumber);
        return true;
    }

    public async Task<bool> PrintUpiSlipAsync(Company company, UpiQrDetails qr,
        CancellationToken ct = default)
    {
        var printer = _settings.ThermalPrinter;
        if (string.IsNullOrWhiteSpace(printer)) return false;

        var paper = _settings.Format == PaperFormat.Thermal58 ? ThermalPaper.Mm58 : ThermalPaper.Mm80;
        var bytes = ThermalReceiptBuilder.BuildUpiSlip(
            company, qr, paper, GetLoc(LanguageFor(null)), _textRaster);

        await Task.Run(() => RawPrinter.Send(printer, bytes), ct);

        Log.Information("Printed a UPI scan-to-pay slip for {Amount:N2}", qr.Amount);
        return true;
    }

    public async Task<bool> PrintCopiesAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default, bool? printUpiQr = null)
    {
        var copies = _settings.CopyCount;
        var printedSomething = false;

        for (var i = 0; i < copies; i++)
        {
            // Only the second copy is marked, and only if the owner wants it marked; further
            // copies are unlabelled duplicates.
            var label = i == 1 && _settings.LabelOfficeCopy ? "Office Copy" : null;

            if (await PrintAsync(company, invoice, label, ct, printUpiQr)) printedSomething = true;
            else return false;
        }

        return printedSomething;
    }

    public async Task<string> SavePdfAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default, bool? printUpiQr = null)
    {
        var folder = _settings.Get(SettingKeys.PdfFolder);
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(DbPaths.DataDirectory, "Invoices");

        var qr = BuildUpiQr(company, invoice, printUpiQr);

        // Resolved here, not inside the Task: "follow the counter" is a question about the UI, and
        // the UI thread is the only place that can answer it.
        var lang = LanguageFor(invoice);
        var loc = GetLoc(lang);

        return await Task.Run(
            () => _pdf.SaveToFile(company, invoice, folder, qr, loc, lang), ct);
    }

    public string PreviewText(Company company, SalesInvoice invoice, PaperFormat format,
        string? copyLabel = null, bool? printUpiQr = null)
    {
        var paper = format == PaperFormat.Thermal58 ? ThermalPaper.Mm58 : ThermalPaper.Mm80;
        var lang = LanguageFor(invoice);

        return ThermalReceiptBuilder.Preview(
            company, invoice, paper, copyLabel, BuildUpiQr(company, invoice, printUpiQr),
            GetLoc(lang), lang);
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


