using FmcgErp.Domain;
using FmcgErp.Printing;

namespace FmcgErp.Tests;

/// <summary>
/// The receipt is a fixed-width character layout, so it can be asserted line by line as text —
/// which is exactly what the on-screen preview renders too.
/// </summary>
public class ThermalReceiptTests
{
    private static Company Shop() => new()
    {
        Name = "Abirami Biscuit Stall",
        City = "Mumbai",
        Phone = "9820011223",
        InvoiceFooterNote = "Goods once sold will not be taken back.",
    };

    private static SalesInvoice Bill()
    {
        var invoice = new SalesInvoice
        {
            InvoiceNumber = "INV/2026-27/10254",
            InvoiceDateUtc = new DateTime(2026, 8, 10, 3, 5, 0, DateTimeKind.Utc),
            CustomerName = "ABC Stores",
            GrandTotal = 630m,
            PaidAmount = 630m,
        };

        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 1, ProductName = "Lays 50g",
            Quantity = 10m, UnitPrice = 18m, LineTotal = 180m,
        });
        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 2, ProductName = "Parle-G",
            Quantity = 20m, UnitPrice = 10m, LineTotal = 200m,
        });
        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 3, ProductName = "Cadbury Dairy Milk",
            Quantity = 5m, UnitPrice = 50m, LineTotal = 250m,
        });

        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Cash, Amount = 630m });
        return invoice;
    }

    [Theory]
    [InlineData(ThermalPaper.Mm58, 32)]
    [InlineData(ThermalPaper.Mm80, 48)]
    public void NoLineIsWiderThanTheRoll(ThermalPaper paper, int width)
    {
        var text = ThermalReceiptBuilder.Preview(Shop(), Bill(), paper);

        foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.True(line.Length <= width, $"'{line}' is {line.Length} chars, max {width}");
    }

    [Fact]
    public void TheReceiptCarriesEverythingTheCustomerNeeds()
    {
        var text = ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80);

        Assert.Contains("ABIRAMI BISCUIT STALL", text);
        Assert.Contains("9820011223", text);
        Assert.Contains("Bill No: 10254", text);
        Assert.Contains("10/08/2026", text);
        Assert.Contains("Customer: ABC Stores", text);
        Assert.Contains("Lays 50g", text);
        Assert.Contains("TOTAL", text);
        Assert.Contains("630.00", text);
        Assert.Contains("Cash", text);
        Assert.Contains("THANK YOU", text);
    }

    [Fact]
    public void TheReceiptCarriesNothingTheCustomerShouldNotSee()
    {
        var text = ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80);

        // The price band a customer sits in is internal and must never be printed.
        foreach (var forbidden in new[]
                 {
                     "Retail", "Wholesale", "Feriwala", "Type:",
                     "HSN", "SKU", "Warehouse", "Profit", "Stock", "Cost",
                 })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void EachItemPrintsItsNameThenTheFigures()
    {
        var text = ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80);
        var lines = text.Split("\r\n").ToList();

        var nameIndex = lines.FindIndex(l => l.StartsWith("Lays 50g"));
        Assert.True(nameIndex >= 0);

        // Quantity, rate and amount sit on the line directly beneath the name.
        var figures = lines[nameIndex + 1];
        Assert.Contains("10", figures);
        Assert.Contains("18.00", figures);
        Assert.Contains("180.00", figures);
    }

    [Fact]
    public void ALongNameWrapsInsteadOfOverflowing()
    {
        var invoice = Bill();
        invoice.Lines[0].ProductName =
            "Balaji Simply Salted Potato Wafers Family Value Pack 200 grams";

        var text = ThermalReceiptBuilder.Preview(Shop(), invoice, ThermalPaper.Mm58);

        foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.True(line.Length <= 32);

        Assert.Contains("Balaji", text);
        Assert.Contains("grams", text);
    }

    [Fact]
    public void AnUnnamedQuickSaleLinePrintsAsItem()
    {
        var invoice = Bill();
        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 4, ProductName = "", IsQuickSale = true,
            Quantity = 5m, UnitPrice = 25m, LineTotal = 125m,
        });

        var text = ThermalReceiptBuilder.Preview(Shop(), invoice, ThermalPaper.Mm80);

        Assert.Contains("Item", text);
        Assert.Contains("125.00", text);
    }

    [Fact]
    public void TheOfficeCopyIsLabelledAndTheCustomerCopyIsNot()
    {
        var labelled = ThermalReceiptBuilder.Preview(
            Shop(), Bill(), ThermalPaper.Mm80, "Office Copy");
        var plain = ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80);

        Assert.Contains("OFFICE COPY", labelled);
        Assert.DoesNotContain("OFFICE COPY", plain);
    }

    [Fact]
    public void AnUnpaidBalanceIsCalledOut()
    {
        var invoice = Bill();
        invoice.Payments.Clear();
        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Cash, Amount = 400m });
        invoice.PaidAmount = 400m;
        invoice.BalanceAmount = 230m;

        var text = ThermalReceiptBuilder.Preview(Shop(), invoice, ThermalPaper.Mm80);

        Assert.Contains("BALANCE DUE", text);
        Assert.Contains("230.00", text);
    }

    [Fact]
    public void TheReceiptStaysShort()
    {
        var text = ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length;

        // Three items should not run past roughly 30 printed lines, or the roll is being wasted.
        Assert.True(lines <= 30, $"receipt used {lines} lines");
    }

    [Fact]
    public void TheEscPosStreamEndsWithACut()
    {
        var bytes = ThermalReceiptBuilder.Build(
            Shop(), Bill(), ThermalPaper.Mm80, openCashDrawer: false);

        // GS V 66 0
        Assert.Equal(new byte[] { 0x1D, (byte)'V', 66, 0 }, bytes[^4..]);
    }
}
