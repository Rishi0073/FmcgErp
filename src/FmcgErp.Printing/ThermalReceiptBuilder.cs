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

    public ThermalReceiptBuilder(ThermalPaper paper)
    {
        _width = paper == ThermalPaper.Mm58 ? 32 : 48;
        // Code page 437 is what virtually every cheap thermal printer boots into.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _encoding = Encoding.GetEncoding(437);
    }

    public int Width => _width;

    /// <param name="copyLabel">
    /// Marks one of two otherwise identical prints, e.g. "OFFICE COPY". Null prints no label.
    /// </param>
    public static byte[] Build(
        Company company, SalesInvoice invoice, ThermalPaper paper, bool openCashDrawer,
        string? copyLabel = null)
    {
        var b = new ThermalReceiptBuilder(paper);
        b.Compose(company, invoice, copyLabel);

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
        Company company, SalesInvoice invoice, ThermalPaper paper, string? copyLabel = null)
    {
        var b = new ThermalReceiptBuilder(paper);
        b.PlainText = true;
        b.Compose(company, invoice, copyLabel);
        return b._plain.ToString();
    }

    private readonly StringBuilder _plain = new();

    /// <summary>Suppresses ESC/POS control bytes and captures the text instead.</summary>
    private bool PlainText { get; set; }

    private void Compose(Company company, SalesInvoice invoice, string? copyLabel)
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
                     string.Join(" ", new[] { company.City, company.Pincode }
                         .Where(x => !string.IsNullOrWhiteSpace(x))),
                     string.IsNullOrWhiteSpace(company.Phone) ? null : $"Ph: {company.Phone}",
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
        Line($"Bill No: {ShortNumber(invoice.InvoiceNumber)}");

        // The separators are quoted and the culture pinned: in a custom format string "/" and
        // ":" are placeholders for the machine's separators, so an unquoted "dd/MM/yyyy" prints
        // as "10-08-2026" on a machine set to dashes. A receipt must not shift with OS locale.
        Pair(
            $"Date: {local.ToString("dd'/'MM'/'yyyy", CultureInfo.InvariantCulture)}",
            $"Time: {local.ToString("HH':'mm", CultureInfo.InvariantCulture)}");

        // The customer's name, never their price band — that is an internal matter.
        if (!string.IsNullOrWhiteSpace(invoice.CustomerName))
            Wrapped($"Customer: {invoice.CustomerName}");

        Divider();

        // ── items ──
        Bold(true);
        Line(ItemHeader());
        Bold(false);
        Divider();

        foreach (var line in invoice.Lines)
        {
            // Full-width name line, so a long wholesale name never squeezes the figures.
            Wrapped(line.DisplayName);
            Line(ItemFigures(line));
        }

        Divider();

        // ── total ──
        Bold(true);
        DoubleSize(true);
        Pair("TOTAL", Amount(invoice.GrandTotal), _width / 2);
        DoubleSize(false);
        Bold(false);
        Divider();

        // ── payment ──
        foreach (var payment in invoice.Payments.Where(p => p.Amount != 0m))
            Pair(PaymentLabel(payment.Mode), Amount(payment.Amount));

        if (invoice.BalanceAmount > 0m)
        {
            Bold(true);
            Pair("BALANCE DUE", Amount(invoice.BalanceAmount));
            Bold(false);
        }

        Line("");
        Center();
        Line($"Items: {invoice.Lines.Count}");

        if (!string.IsNullOrWhiteSpace(company.InvoiceFooterNote))
        {
            Line("");
            Wrapped(company.InvoiceFooterNote);
        }

        Line("");
        Bold(true);
        Line("THANK YOU");
        Bold(false);
        Left();
    }

    /// <summary>"ITEM        QTY   RATE     AMT", sized to the roll.</summary>
    private string ItemHeader()
    {
        var amt = "AMT".PadLeft(9);
        var rate = "RATE".PadLeft(8);
        var qty = "QTY".PadLeft(5);
        var item = "ITEM".PadRight(Math.Max(0, _width - amt.Length - rate.Length - qty.Length));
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

    private static string PaymentLabel(PaymentMode mode) => mode switch
    {
        PaymentMode.Upi => "Online/UPI",
        PaymentMode.Credit => "Credit",
        PaymentMode.BankTransfer => "Bank",
        _ => mode.ToString(),
    };

    /// <summary>"INV/2026-27/00042" wastes a line; the running number is what anyone quotes.</summary>
    private static string ShortNumber(string invoiceNumber)
    {
        var slash = invoiceNumber.LastIndexOf('/');
        return slash >= 0 ? invoiceNumber[(slash + 1)..].TrimStart('0') : invoiceNumber;
    }

    // ───────────────────────── primitives ─────────────────────────

    public void Initialize() => Raw(Esc, (byte)'@');
    public void Left() => Raw(Esc, (byte)'a', 0);
    public void Center() => Raw(Esc, (byte)'a', 1);
    public void Bold(bool on) => Raw(Esc, (byte)'E', (byte)(on ? 1 : 0));
    private bool _doubleSize;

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

        var bytes = _encoding.GetBytes(text + "\n");
        _stream.Write(bytes, 0, bytes.Length);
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

        var gap = Math.Max(1, w - left.Length - right.Length);
        Line(left + new string(' ', gap) + right);
    }

    /// <summary>Splits text too wide for the roll across as many lines as it needs.</summary>
    public void Wrapped(string text, int? width = null)
    {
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

    private void Raw(params byte[] bytes)
    {
        if (PlainText) return;
        _stream.Write(bytes, 0, bytes.Length);
    }

    public byte[] ToArray() => _stream.ToArray();
}
