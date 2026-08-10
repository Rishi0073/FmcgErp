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
/// Renders an invoice into an ESC/POS byte stream for a 58 mm or 80 mm thermal printer.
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
    /// Printed under the header to tell two otherwise identical copies apart, e.g. "CUSTOMER COPY"
    /// or "OFFICE COPY". Null prints a single unlabelled receipt.
    /// </param>
    public static byte[] Build(
        Company company, SalesInvoice invoice, ThermalPaper paper, bool openCashDrawer,
        string? copyLabel = null)
    {
        var b = new ThermalReceiptBuilder(paper);

        b.Initialize();
        b.Center();
        b.DoubleSize(true);
        b.Line(company.Name);
        b.DoubleSize(false);

        if (!string.IsNullOrWhiteSpace(company.Address1)) b.Line(company.Address1);
        if (!string.IsNullOrWhiteSpace(company.City)) b.Line(company.City);
        if (!string.IsNullOrWhiteSpace(company.Phone)) b.Line($"Ph: {company.Phone}");
        if (!string.IsNullOrWhiteSpace(company.Gstin)) b.Line($"GSTIN: {company.Gstin}");

        if (!string.IsNullOrWhiteSpace(copyLabel))
        {
            b.Bold(true);
            b.Line(copyLabel.ToUpperInvariant());
            b.Bold(false);
        }

        b.Left();
        b.Divider();
        b.Line($"Bill : {invoice.InvoiceNumber}");
        b.Line($"Date : {invoice.InvoiceDateUtc.ToLocalTime():dd-MM-yyyy HH:mm}");
        b.Line($"Cust : {Truncate(invoice.CustomerName, b._width - 7)}");
        if (!string.IsNullOrWhiteSpace(invoice.CustomerMobile))
            b.Line($"Mob  : {invoice.CustomerMobile}");
        if (!string.IsNullOrWhiteSpace(invoice.CustomerGstin))
            b.Line($"GSTIN: {invoice.CustomerGstin}");
        b.Divider();

        b.ItemHeader();
        foreach (var line in invoice.Lines) b.Item(line);

        b.Divider();
        b.Amount("Sub Total", invoice.TaxableAmount);

        if (invoice.LineDiscountTotal + invoice.BillDiscountAmount > 0m)
            b.Amount("Discount", -(invoice.LineDiscountTotal + invoice.BillDiscountAmount));

        if (invoice.IsIntraState)
        {
            if (invoice.CgstAmount > 0m) b.Amount("CGST", invoice.CgstAmount);
            if (invoice.SgstAmount > 0m) b.Amount("SGST", invoice.SgstAmount);
        }
        else if (invoice.IgstAmount > 0m)
        {
            b.Amount("IGST", invoice.IgstAmount);
        }

        if (invoice.CessAmount > 0m) b.Amount("Cess", invoice.CessAmount);
        if (invoice.RoundOff != 0m) b.Amount("Round Off", invoice.RoundOff);

        b.Divider();
        b.Bold(true);
        b.DoubleSize(true);
        b.Amount("TOTAL", invoice.GrandTotal, doubleWidth: true);
        b.DoubleSize(false);
        b.Bold(false);
        b.Divider();

        foreach (var payment in invoice.Payments)
            b.Amount(payment.Mode.ToString(), payment.Amount);

        if (invoice.BalanceAmount > 0m)
        {
            b.Bold(true);
            b.Amount("BALANCE DUE", invoice.BalanceAmount);
            b.Bold(false);
        }

        b.Line("");
        b.Center();
        b.Line($"Items: {invoice.Lines.Count}   Qty: {invoice.Lines.Sum(l => l.Quantity):0.###}");
        if (!string.IsNullOrWhiteSpace(company.InvoiceFooterNote))
            b.Wrapped(company.InvoiceFooterNote);
        b.Line("");
        b.Line("Thank you, visit again!");
        b.Feed(3);

        if (openCashDrawer) b.KickCashDrawer();
        b.Cut();

        return b.ToArray();
    }

    public void Initialize() => Raw(Esc, (byte)'@');
    public void Left() => Raw(Esc, (byte)'a', 0);
    public void Center() => Raw(Esc, (byte)'a', 1);
    public void Right() => Raw(Esc, (byte)'a', 2);
    public void Bold(bool on) => Raw(Esc, (byte)'E', (byte)(on ? 1 : 0));
    public void DoubleSize(bool on) => Raw(Esc, (byte)'!', (byte)(on ? 0x30 : 0x00));
    public void Feed(int lines) => Raw(Esc, (byte)'d', (byte)lines);

    /// <summary>GS V 66 — partial cut, leaving a tab so the receipt does not fall on the floor.</summary>
    public void Cut() => Raw(Gs, (byte)'V', 66, 0);

    /// <summary>ESC p — pulses pin 2 of the RJ11 drawer port for 50 ms.</summary>
    public void KickCashDrawer() => Raw(Esc, (byte)'p', 0, 25, 250);

    public void Line(string text)
    {
        var bytes = _encoding.GetBytes(text + "\n");
        _stream.Write(bytes, 0, bytes.Length);
    }

    public void Divider() => Line(new string('-', _width));

    /// <summary>Splits text that is wider than the roll onto as many lines as it needs.</summary>
    public void Wrapped(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();

        foreach (var word in words)
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > _width)
            {
                Line(current.ToString());
                current.Clear();
            }

            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }

        if (current.Length > 0) Line(current.ToString());
    }

    private void ItemHeader()
    {
        // 58 mm is too narrow for a columnar header, so the item name gets its own line there.
        Line(_width >= 48
            ? "Item                 Qty   Rate    Amount"
            : "Item            Qty  Rate   Amount");
    }

    private void Item(SalesInvoiceLine line)
    {
        var qty = line.Quantity % 1m == 0m ? $"{line.Quantity:0}" : $"{line.Quantity:0.###}";
        var rate = $"{line.UnitPrice:0.00}";
        var amount = $"{line.LineTotal:0.00}";

        // Name on its own row keeps long FMCG names ("Balaji Simply Salted Wafers 30g") readable.
        // DisplayName covers Quick Sale lines that were never given a name.
        Line(Truncate(line.DisplayName, _width));

        var right = $"{qty} x {rate}".PadRight(_width - amount.Length - 2);
        Line("  " + right[..Math.Max(0, _width - amount.Length - 2)] + amount);
    }

    private void Amount(string label, decimal value, bool doubleWidth = false)
    {
        // Double-width glyphs consume two columns each, so the usable width halves.
        var width = doubleWidth ? _width / 2 : _width;
        var text = $"{value:0.00}";
        var pad = Math.Max(1, width - label.Length - text.Length);
        Line(label + new string(' ', pad) + text);
    }

    private void Raw(params byte[] bytes) => _stream.Write(bytes, 0, bytes.Length);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..Math.Max(0, max - 1)] + ".";

    public byte[] ToArray() => _stream.ToArray();
}
