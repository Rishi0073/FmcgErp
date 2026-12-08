using System.Globalization;
using System.Text;
using FmcgErp.Domain;

namespace FmcgErp.Printing;

public enum ThermalPaper
{
    /// <summary>58 mm roll — 32 characters per line in Font A.</summary>
    Mm58 = 58,
    /// <summary>80 mm roll — 48 characters per line in Font A.</summary>
    Mm80 = 80,
}

/// <summary>
/// Builds the compact vertical receipt for a 58 mm or 80 mm thermal printer.
///
/// This is a layout in its own right, not the A4 invoice made small. A receipt roll is a narrow
/// column of fixed-width characters, so everything is laid out in character cells, the item name
/// gets its own full-width line, and the figures sit on the line beneath it. Nothing that costs
/// paper without helping the customer is printed.
/// </summary>
public class ThermalReceiptBuilder
{
    private const byte Esc = 0x1B;
    private const byte Gs = 0x1D;

    private readonly MemoryStream _stream = new();
    private readonly int _width;
    private readonly Encoding _encoding;

    private readonly int _dots;

    /// <summary>
    /// Draws lines the code page cannot carry. Null means text-only: the receipt comes out exactly
    /// as it did before rasters existed, which is what every English bill still does.
    /// </summary>
    private readonly IReceiptTextRaster? _textRaster;

    public ThermalReceiptBuilder(ThermalPaper paper, IReceiptTextRaster? textRaster = null)
    {
        _width = paper == ThermalPaper.Mm58 ? 32 : 48;

        // Printable dots across the head: the near-universal 203 dpi figures for each roll.
        _dots = paper == ThermalPaper.Mm58 ? 384 : 576;

        _textRaster = textRaster;

        // Code page 437 is what virtually every cheap thermal printer boots into.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _encoding = Encoding.GetEncoding(437);
    }

    public int Width => _width;

    /// <param name="copyLabel">
    /// Marks one of two otherwise identical prints, e.g. "OFFICE COPY". Null prints no label.
    /// </param>
    /// <param name="upiQr">
    /// Scan-to-pay block for whatever is still owed. Null prints no QR.
    /// </param>
    /// <param name="languageCode">
    /// Which of each line's snapshotted names to print — "en", "hi" or "ta". Null prints the
    /// English name, so an old bill saved before bill languages existed still prints.
    /// </param>
    /// <param name="textRaster">
    /// Draws Hindi and Tamil, which no ESC/POS code page can express. Null keeps the receipt
    /// text-only.
    /// </param>
    public static byte[] Build(
        Company company, SalesInvoice invoice, ThermalPaper paper, bool openCashDrawer,
        string? copyLabel = null, UpiQrDetails? upiQr = null, Func<string, string>? loc = null,
        string? languageCode = null, IReceiptTextRaster? textRaster = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper, textRaster);
        b.Compose(company, invoice, l, languageCode, copyLabel, upiQr);

        // Just enough feed to clear the cutter. Anything more is wasted roll on every sale.
        b.Feed(2);
        if (openCashDrawer) b.KickCashDrawer();
        b.Cut();

        return b.ToArray();
    }

    /// <summary>
    /// Renders the same receipt as plain text for the on-screen preview, so what the cashier
    /// sees in Settings is the exact character layout that will hit the paper.
    /// </summary>
    public static string Preview(
        Company company, SalesInvoice invoice, ThermalPaper paper, string? copyLabel = null,
        UpiQrDetails? upiQr = null, Func<string, string>? loc = null, string? languageCode = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper);
        b.PlainText = true;
        b.Compose(company, invoice, l, languageCode, copyLabel, upiQr);
        return b._plain.ToString();
    }

    /// <summary>
    /// The credit note for goods brought back. Same narrow layout as a receipt, and the same
    /// privacy rule: the customer's price band never appears, only what they were charged.
    /// </summary>
    public static byte[] BuildCreditNote(
        Company company, SalesReturn salesReturn, ThermalPaper paper, Func<string, string>? loc = null,
        bool openCashDrawer = false, string? languageCode = null, IReceiptTextRaster? textRaster = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper, textRaster);
        b.ComposeCreditNote(company, salesReturn, l, languageCode);

        b.Feed(2);
        if (openCashDrawer) b.KickCashDrawer();
        b.Cut();

        return b.ToArray();
    }

    /// <summary>The credit note as plain text, for the on-screen preview.</summary>
    public static string PreviewCreditNote(
        Company company, SalesReturn salesReturn, ThermalPaper paper, Func<string, string>? loc = null,
        string? languageCode = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper) { PlainText = true };
        b.ComposeCreditNote(company, salesReturn, l, languageCode);
        return b._plain.ToString();
    }

    /// <summary>
    /// A standalone "Scan to Pay" slip — printed before any bill exists to be saved. For the
    /// counter moment where showing the phone screen across the till is awkward, or the cashier
    /// wants the customer to have the QR on paper while the sale is still being rung up.
    /// </summary>
    public static byte[] BuildUpiSlip(
        Company company, UpiQrDetails qr, ThermalPaper paper, Func<string, string>? loc = null,
        IReceiptTextRaster? textRaster = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper, textRaster);
        b.ComposeUpiSlip(company, qr, l);
        b.Feed(2);
        b.Cut();
        return b.ToArray();
    }

    /// <summary>The slip as plain text, for the on-screen preview.</summary>
    public static string PreviewUpiSlip(Company company, UpiQrDetails qr, ThermalPaper paper, Func<string, string>? loc = null)
    {
        var l = loc ?? PrintStrings.English;
        var b = new ThermalReceiptBuilder(paper) { PlainText = true };
        b.ComposeUpiSlip(company, qr, l);
        return b._plain.ToString();
    }

    private void ComposeUpiSlip(Company company, UpiQrDetails qr, Func<string, string> loc)
    {
        Initialize();

        Center();
        DoubleSize(true);
        Wrapped(company.Name.ToUpperInvariant(), _width / 2);
        DoubleSize(false);
        Divider();

        Bold(true);
        Line(loc("Print_ScanToPay"));
        Bold(false);
        Line("");
        QrCode(qr.Link);
        Line("");
        Line($"{loc("Print_Pay")} {Amount(qr.Amount)}");
        Wrapped($"UPI: {qr.UpiId}");

        Divider();
        // This is deliberately not styled like a bill: it must never be mistaken for one, since
        // nothing has been saved and no payment is confirmed yet.
        Wrapped(loc("Print_NotABill"));
        Left();
    }

    private void ComposeCreditNote(
        Company company, SalesReturn salesReturn, Func<string, string> loc, string? languageCode = null)
    {
        Initialize();

        Center();
        DoubleSize(true);
        Wrapped(company.Name.ToUpperInvariant(), _width / 2);
        DoubleSize(false);

        foreach (var line in new[]
                 {
                     company.Address1,
                     company.Address2,
                     string.Join(" ", new[] { company.City, company.Pincode }
                         .Where(x => !string.IsNullOrWhiteSpace(x))),
                     string.IsNullOrWhiteSpace(company.Phone) ? null : $"Ph: {company.Phone}",
                     string.IsNullOrWhiteSpace(company.Gstin) ? null : $"GSTIN: {company.Gstin}",
                     string.IsNullOrWhiteSpace(company.FssaiNumber) ? null : $"FSSAI: {company.FssaiNumber}",
                 }.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            Wrapped(line!);
        }

        Bold(true);
        Line(loc("Print_CreditNote"));
        Bold(false);

        Left();
        Divider();

        var local = salesReturn.ReturnedAtUtc.ToLocalTime();
        Line($"{loc("Print_ReturnNo")}: {ShortNumber(salesReturn.ReturnNumber)}");
        Line($"{loc("Print_AgainstBill")}: {ShortNumber(salesReturn.InvoiceNumber)}");
        Pair(
            $"{loc("Print_Date")}: {local.ToString("dd'/'MM'/'yyyy", CultureInfo.InvariantCulture)}",
            $"{loc("Print_Time")}: {local.ToString("HH':'mm", CultureInfo.InvariantCulture)}");

        // The customer's name, never their price band.
        if (!string.IsNullOrWhiteSpace(salesReturn.CustomerName))
            Wrapped($"{loc("Print_Customer")}: {salesReturn.CustomerName}");

        Divider();

        Bold(true);
        ItemHeaderLine(loc);
        Bold(false);
        Divider();

        foreach (var line in salesReturn.Lines)
        {
            Wrapped(line.LocalizedName(languageCode));
            Line(ReturnFigures(line));
        }

        Divider();

        Bold(true);
        DoubleSize(true);
        Pair(loc("Finance_Amount"), Amount(salesReturn.ReturnAmount), _width / 2);
        DoubleSize(false);
        Bold(false);
        Divider();

        Line(salesReturn.Settlement switch
        {
            ReturnSettlement.RefundCash => loc("Print_RefundedCash"),
            ReturnSettlement.RefundOnline => loc("Print_RefundedOnline"),
            _ => loc("Print_TakenOffOutstanding"),
        });

        if (!string.IsNullOrWhiteSpace(salesReturn.Reason))
            Wrapped($"{loc("Print_Reason")}: {salesReturn.Reason}");

        Line("");
        Center();
        Line($"{loc("Print_Items")}: {salesReturn.Lines.Count}");
        Line("");
        Bold(true);
        Line(loc("Print_ThankYou"));
        Bold(false);
        Left();
    }

    private string ReturnFigures(SalesReturnLine line)
    {
        var amount = Amount(line.LineTotal).PadLeft(9);
        var rate = Amount(line.UnitPrice).PadLeft(8);
        var qty = Quantity(line.Quantity).PadLeft(5);
        var pad = new string(' ', Math.Max(0, _width - amount.Length - rate.Length - qty.Length));

        return (pad + qty + rate + amount)[.._width];
    }

    private readonly StringBuilder _plain = new();

    /// <summary>Suppresses ESC/POS control bytes and captures the text instead.</summary>
    private bool PlainText { get; set; }

    private void Compose(
        Company company, SalesInvoice invoice, Func<string, string> loc, string? languageCode,
        string? copyLabel, UpiQrDetails? upiQr = null)
    {
        Initialize();

        // ── header ──
        Center();
        DoubleSize(true);
        Wrapped(company.Name.ToUpperInvariant(), _width / 2);
        DoubleSize(false);

        foreach (var line in new[]
                 {
                     company.Address1,
                     company.Address2,
                     string.Join(" ", new[] { company.City, company.Pincode }
                         .Where(x => !string.IsNullOrWhiteSpace(x))),
                     string.IsNullOrWhiteSpace(company.Phone) ? null : $"Ph: {company.Phone}",
                     string.IsNullOrWhiteSpace(company.Gstin) ? null : $"GSTIN: {company.Gstin}",
                     string.IsNullOrWhiteSpace(company.FssaiNumber) ? null : $"FSSAI: {company.FssaiNumber}",
                 }.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            Wrapped(line!);
        }

        if (!string.IsNullOrWhiteSpace(copyLabel))
        {
            Bold(true);
            Line(copyLabel.ToUpperInvariant());
            Bold(false);
        }

        Left();
        Divider();

        // ── bill meta ──
        var local = invoice.InvoiceDateUtc.ToLocalTime();
        Line($"{loc("Print_BillNo")}: {ShortNumber(invoice.InvoiceNumber)}");

        // The separators are quoted and the culture pinned: in a custom format string "/" and
        // ":" are placeholders for the machine's separators, so an unquoted "dd/MM/yyyy" prints
        // as "10-08-2026" on a machine set to dashes. A receipt must not shift with OS locale.
        Pair(
            $"{loc("Print_Date")}: {local.ToString("dd'/'MM'/'yyyy", CultureInfo.InvariantCulture)}",
            $"{loc("Print_Time")}: {local.ToString("HH':'mm", CultureInfo.InvariantCulture)}");

        // The customer's name, never their price band — that is an internal matter.
        if (!string.IsNullOrWhiteSpace(invoice.CustomerName))
            Wrapped($"{loc("Print_Customer")}: {invoice.CustomerName}");

        Divider();

        // ── items ──
        Bold(true);
        ItemHeaderLine(loc);
        Bold(false);
        Divider();

        foreach (var line in invoice.Lines)
        {
            // Full-width name line, so a long wholesale name never squeezes the figures.
            Wrapped(line.LocalizedName(languageCode));
            Line(ItemFigures(line));
        }

        Divider();

        // ── total ──
        Bold(true);
        DoubleSize(true);
        Pair(loc("Print_Total"), Amount(invoice.GrandTotal), _width / 2);
        DoubleSize(false);
        Bold(false);
        Divider();

        // ── payment ──
        foreach (var payment in invoice.Payments.Where(p => p.Amount != 0m))
            Pair(PrintLabels.Payment(payment.Mode, loc), Amount(payment.Amount));

        if (invoice.BalanceAmount > 0m)
        {
            Bold(true);
            Pair(loc("Print_BalanceDue"), Amount(invoice.BalanceAmount));
            Bold(false);
        }

        // ── scan to pay ──
        // Only ever for money still owed. Printing a QR for the full total on a bill that has
        // already been settled would invite the customer to pay twice.
        if (upiQr is not null && upiQr.Amount > 0m)
        {
            Divider();
            Center();
            Bold(true);
            Line(loc("Print_ScanToPay"));
            Bold(false);
            Line("");
            QrCode(upiQr.Link);
            Line("");
            Line($"{loc("Print_Pay")} {Amount(upiQr.Amount)}");
            Wrapped($"UPI: {upiQr.UpiId}");
            Left();
        }

        Line("");
        Center();
        Line($"{loc("Print_Items")}: {invoice.Lines.Count}");

        if (!string.IsNullOrWhiteSpace(company.InvoiceFooterNote))
        {
            Line("");
            Wrapped(company.InvoiceFooterNote);
        }

        Line("");
        Bold(true);
        Line(loc("Print_ThankYou"));
        Bold(false);
        Left();
    }

    /// <summary>
    /// Emits the column header.
    ///
    /// Padding captions into fixed columns only lines up in a code page the printer has, and
    /// slicing to the roll width would cut a Tamil word mid-cluster. So a header the encoder
    /// cannot carry is drawn as a bitmap with the three figure captions grouped on the right; the
    /// ASCII figures beneath it keep their exact columns either way.
    /// </summary>
    private void ItemHeaderLine(Func<string, string> loc)
    {
        var item = loc("Print_Item");
        var qty = loc("Print_Qty");
        var rate = loc("Print_Rate");
        var amt = loc("Print_Amt");

        // The preview stays on the padded path whatever the language: it is character-cell text on
        // screen, and this is the one line whose result is guaranteed to be exactly a roll wide.
        if (PlainText || (CanEncode(item) && CanEncode(qty) && CanEncode(rate) && CanEncode(amt)))
        {
            Line(ItemHeader(loc));
            return;
        }

        Pair(item, $"{qty}  {rate}  {amt}");
    }

    /// <summary>"ITEM        QTY   RATE     AMT", sized to the roll.</summary>
    private string ItemHeader(Func<string, string> loc)
    {
        var amt = loc("Print_Amt").PadLeft(9);
        var rate = loc("Print_Rate").PadLeft(8);
        var qty = loc("Print_Qty").PadLeft(5);
        var item = loc("Print_Item").PadRight(Math.Max(0, _width - amt.Length - rate.Length - qty.Length));
        return (item + qty + rate + amt)[.._width];
    }

    /// <summary>Indented figures under the name: "   10  x  18.00   180.00".</summary>
    private string ItemFigures(SalesInvoiceLine line)
    {
        var amount = Amount(line.LineTotal).PadLeft(9);
        var rate = Amount(line.UnitPrice).PadLeft(8);
        var qty = Quantity(line.Quantity).PadLeft(5);
        var pad = new string(' ', Math.Max(0, _width - amount.Length - rate.Length - qty.Length));

        return (pad + qty + rate + amount)[.._width];
    }

    private static string Amount(decimal value) => value.ToString("0.00");

    private static string Quantity(decimal value) =>
        value % 1m == 0m ? value.ToString("0") : value.ToString("0.###");

    /// <summary>"INV/2026-27/00042" wastes a line; the running number is what anyone quotes.</summary>
    private static string ShortNumber(string invoiceNumber)
    {
        var slash = invoiceNumber.LastIndexOf('/');
        return slash >= 0 ? invoiceNumber[(slash + 1)..].TrimStart('0') : invoiceNumber;
    }

    // ───────────────────────── primitives ─────────────────────────

    public void Initialize() => Raw(Esc, (byte)'@');

    public void Left()
    {
        _centered = false;
        Raw(Esc, (byte)'a', 0);
    }

    public void Center()
    {
        _centered = true;
        Raw(Esc, (byte)'a', 1);
    }

    public void Bold(bool on)
    {
        _bold = on;
        Raw(Esc, (byte)'E', (byte)(on ? 1 : 0));
    }

    // Bold, centring and double size are print-head modes, so the builder does not otherwise need
    // to remember them. A bitmap line does: ESC E, ESC a and ESC ! govern characters and leave a
    // raster untouched, so the renderer has to be told what the line would have looked like.
    private bool _doubleSize;
    private bool _bold;
    private bool _centered;

    public void DoubleSize(bool on)
    {
        _doubleSize = on;
        Raw(Esc, (byte)'!', (byte)(on ? 0x30 : 0x00));
    }
    public void Feed(int lines) => Raw(Esc, (byte)'d', (byte)lines);

    /// <summary>GS V 66 — partial cut, leaving a tab so the receipt does not drop on the floor.</summary>
    public void Cut() => Raw(Gs, (byte)'V', 66, 0);

    /// <summary>ESC p — pulses pin 2 of the drawer's RJ11 port for 50 ms.</summary>
    public void KickCashDrawer() => Raw(Esc, (byte)'p', 0, 25, 250);

    public void Line(string text)
    {
        if (PlainText)
        {
            _plain.AppendLine(text);
            return;
        }

        // Devanagari and Tamil are absent from every ESC/POS code page, so a line the encoder
        // cannot carry is drawn as a bitmap instead. Anything that does round-trip — figures,
        // dividers, English — stays fast, crisp, cheap monospace text.
        if (!CanEncode(text) && RasterLine(text, null)) return;

        var bytes = _encoding.GetBytes(text + "\n");
        _stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// Whether the printer's code page can genuinely represent this text.
    ///
    /// Code page 437 substitutes '?' for everything it lacks, so a string that survives the round
    /// trip is one the head can actually print. A literal '?' the cashier typed round-trips too,
    /// which is why this is a round-trip test and not a search for question marks.
    /// </summary>
    private bool CanEncode(string text) =>
        string.IsNullOrEmpty(text) || _encoding.GetString(_encoding.GetBytes(text)) == text;

    /// <summary>
    /// Draws one line as a bitmap. Returns false when there is no renderer to draw it — the caller
    /// then sends the text as characters, which is the best a text-only path can do.
    /// </summary>
    private bool RasterLine(string text, string? right)
    {
        if (PlainText || _textRaster is null) return false;

        var rendered = _textRaster.Render(
            new ReceiptTextRequest(text, right, _bold, _doubleSize, _centered, _dots));

        if (rendered is null || rendered.WidthDots <= 0 || rendered.HeightDots <= 0) return false;

        WriteRaster(rendered.Dots, rendered.WidthDots, rendered.HeightDots);
        return true;
    }

    public void Divider() => Line(new string('-', _width));

    /// <summary>Label left, value right, on one line.</summary>
    private void Pair(string left, string right, int? width = null)
    {
        var w = width ?? _width;

        // Double-size glyphs occupy two cells each, so callers pass half the width. The preview
        // draws at single width, so widen it back out — otherwise the total looks misaligned on
        // screen even though it lands flush right on the paper.
        if (PlainText && _doubleSize) w = _width;

        // Space padding only aligns anything in fixed-width cells. Once either side has to be
        // drawn, the whole line is drawn as one image with the value positioned flush right in
        // dots, so a Tamil label and its amount still land at opposite edges of the roll.
        if ((!CanEncode(left) || !CanEncode(right)) && RasterLine(left, right)) return;

        var gap = Math.Max(1, w - left.Length - right.Length);
        Line(left + new string(' ', gap) + right);
    }

    /// <summary>Splits text too wide for the roll across as many lines as it needs.</summary>
    public void Wrapped(string text, int? width = null)
    {
        // Wrapping by character count presumes every character is one cell wide. A bitmap line is
        // proportional and its scripts stack marks onto their consonants, so hand the whole string
        // over and let the renderer wrap it in dots.
        if (!CanEncode(text) && RasterLine(text, null)) return;

        var w = width ?? _width;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();

        foreach (var word in words)
        {
            // A single word longer than the roll has to be chopped, or it would never fit.
            if (word.Length > w)
            {
                if (current.Length > 0) { Line(current.ToString()); current.Clear(); }

                for (var i = 0; i < word.Length; i += w)
                    Line(word.Substring(i, Math.Min(w, word.Length - i)));
                continue;
            }

            if (current.Length > 0 && current.Length + 1 + word.Length > w)
            {
                Line(current.ToString());
                current.Clear();
            }

            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }

        if (current.Length > 0) Line(current.ToString());
    }

    /// <summary>
    /// Prints a QR as a raster bitmap (GS v 0) rather than using the printer's own QR command.
    /// The native command is faster but is missing or subtly different on much of the cheap
    /// hardware a shop actually buys; a raster image prints identically on anything that can
    /// print a logo.
    /// </summary>
    public void QrCode(string link)
    {
        var modules = UpiQr.Matrix(link);
        var count = modules.GetLength(0);
        if (count == 0) return;

        // Sized to a physical target rather than a share of the roll: a phone camera needs
        // roughly 20 mm square regardless of paper width, and a percentage of a 58 mm roll comes
        // out too small to scan. 152 dots is ~19 mm at 203 dpi. Capped at 45% of the head so a
        // dense symbol still fits, and at 8 so a short link does not print a giant square.
        const int TargetDots = 152;
        var wanted = (TargetDots + count - 1) / count;               // round up
        var fits = Math.Max(1, _dots * 45 / 100 / count);

        var scale = Math.Max(2, Math.Min(8, Math.Min(wanted, fits)));
        var qrDots = count * scale;

        if (PlainText)
        {
            DrawQrPlaceholder(qrDots);
            return;
        }

        // Blow each module up to a square of dots, then hand it to the shared emitter.
        var dots = new bool[qrDots, qrDots];

        for (var y = 0; y < qrDots; y++)
        for (var x = 0; x < qrDots; x++)
            dots[y, x] = modules[y / scale, x / scale];

        WriteRaster(dots, qrDots, qrDots);
    }

    /// <summary>
    /// Emits a bitmap as one GS v 0 block, centred across the head.
    ///
    /// Shared by the QR symbol and by text the code page cannot carry, because both need exactly
    /// the same thing: a row-packed image the full width of the head. Centring is done by padding
    /// inside the block rather than with ESC a, which cheap hardware applies to rasters
    /// inconsistently or not at all.
    /// </summary>
    private void WriteRaster(bool[,] dots, int widthDots, int heightDots)
    {
        if (PlainText) return;

        // An injected renderer could disagree with the size it reported; trust the array.
        heightDots = Math.Min(heightDots, dots.GetLength(0));
        widthDots = Math.Min(widthDots, dots.GetLength(1));
        if (widthDots <= 0 || heightDots <= 0) return;

        var rowBytes = _dots / 8;
        var leftPad = Math.Max(0, (_dots - widthDots) / 2);

        // GS v 0: m=0 (normal density), then width in bytes and height in dots, little-endian.
        Raw(Gs, (byte)'v', (byte)'0', 0,
            (byte)(rowBytes & 0xFF), (byte)(rowBytes >> 8),
            (byte)(heightDots & 0xFF), (byte)(heightDots >> 8));

        var raster = new byte[rowBytes * heightDots];

        for (var y = 0; y < heightDots; y++)
        {
            var rowStart = y * rowBytes;

            for (var x = 0; x < widthDots; x++)
            {
                if (!dots[y, x]) continue;

                var dotX = leftPad + x;
                if (dotX >= _dots) break;

                // Each byte carries eight horizontal dots, most significant bit leftmost.
                raster[rowStart + (dotX / 8)] |= (byte)(0x80 >> (dotX % 8));
            }
        }

        _stream.Write(raster, 0, raster.Length);
    }

    /// <summary>
    /// Stands in for the QR in the on-screen preview, at the height the real symbol will occupy
    /// so the preview does not understate how much roll the bill uses.
    /// </summary>
    private void DrawQrPlaceholder(int qrDots)
    {
        const string Label = "[QR CODE]";

        // A character cell is roughly 24 dots tall and 12 wide on a 203 dpi head.
        var rows = Math.Max(3, qrDots / 24);

        // Wide enough for the label and its borders, but never wider than the roll — on 58 mm
        // paper the box would otherwise be narrower than the text it has to hold.
        var cells = Math.Clamp(qrDots / 12, Label.Length + 2, _width);

        var inner = cells - 2;
        Line("+" + new string('-', inner) + "+");

        for (var i = 0; i < rows; i++)
        {
            var text = i == rows / 2 ? Label : "";
            var pad = Math.Max(0, (inner - text.Length) / 2);
            var tail = Math.Max(0, inner - pad - text.Length);

            Line("|" + new string(' ', pad) + text + new string(' ', tail) + "|");
        }

        Line("+" + new string('-', inner) + "+");
    }

    private void Raw(params byte[] bytes)
    {
        if (PlainText) return;
        _stream.Write(bytes, 0, bytes.Length);
    }

    public byte[] ToArray() => _stream.ToArray();
}


