using FmcgErp.Core.Billing;
using FmcgErp.Domain;

namespace FmcgErp.Tests;

public class InvoiceCalculatorTests
{
    private sealed class Line : IBillLineInput
    {
        public decimal Quantity { get; init; } = 1m;
        public decimal UnitPrice { get; init; }
        public DiscountType DiscountType { get; init; }
        public decimal DiscountValue { get; init; }
        public decimal GstRate { get; init; }
        public decimal CessRate { get; init; }
        public bool IsPriceInclusiveOfTax { get; init; } = true;
    }

    [Fact]
    public void EmptyBill_HasZeroTotals()
    {
        var totals = InvoiceCalculator.Compute(Array.Empty<IBillLineInput>(), 0m, true);
        Assert.Equal(0m, totals.GrandTotal);
    }

    [Fact]
    public void SingleMrpLine_TotalsToTheShelfPrice()
    {
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[] { new Line { Quantity = 3m, UnitPrice = 20m, GstRate = 5m } },
            billDiscountAmount: 0m, isIntraState: true);

        Assert.Equal(60m, totals.Gross);
        Assert.Equal(60m, totals.SubTotal);
        Assert.Equal(60m, totals.GrandTotal);
        Assert.Equal(0m, totals.RoundOff);
        Assert.Equal(totals.Taxable + totals.TotalGst + totals.Cess, totals.SubTotal);
    }

    [Fact]
    public void MixedRateBill_KeepsEachLineOnItsOwnRate()
    {
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[]
            {
                new Line { Quantity = 2m, UnitPrice = 10m, GstRate = 5m },   // namkeen
                new Line { Quantity = 1m, UnitPrice = 118m, GstRate = 18m }, // chocolate
            },
            0m, isIntraState: true);

        Assert.Equal(138m, totals.Gross);
        // 20 inclusive of 5% -> 19.05 taxable; 118 inclusive of 18% -> 100 taxable.
        Assert.Equal(119.05m, totals.Taxable);
        Assert.Equal(138m, totals.SubTotal);
    }

    [Fact]
    public void BillDiscount_IsSpreadAcrossLinesAndFullyAccountedFor()
    {
        var lines = new IBillLineInput[]
        {
            new Line { Quantity = 1m, UnitPrice = 100m, GstRate = 5m },
            new Line { Quantity = 1m, UnitPrice = 200m, GstRate = 18m },
            new Line { Quantity = 1m, UnitPrice = 33m, GstRate = 12m },
        };

        var totals = InvoiceCalculator.Compute(lines, billDiscountAmount: 50m, isIntraState: true);

        var distributed = totals.Lines.Sum(l => l.BillDiscountShare);
        Assert.Equal(50m, distributed);
        Assert.Equal(50m, totals.BillDiscountAmount);
        Assert.Equal(333m - 50m, totals.SubTotal);
    }

    [Fact]
    public void BillDiscount_CannotExceedTheBillValue()
    {
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[] { new Line { UnitPrice = 100m, GstRate = 5m } },
            billDiscountAmount: 5000m, isIntraState: true);

        Assert.Equal(100m, totals.BillDiscountAmount);
        Assert.Equal(0m, totals.GrandTotal);
    }

    [Fact]
    public void GrandTotal_IsRoundedToTheNearestRupeeWithRoundOffRecorded()
    {
        // 3 x 33.33 exclusive of 5% = 99.99 + 5.00 = 104.99 -> bills at 105.
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[]
            {
                new Line
                {
                    Quantity = 3m, UnitPrice = 33.33m, GstRate = 5m,
                    IsPriceInclusiveOfTax = false,
                },
            },
            0m, isIntraState: true);

        Assert.Equal(totals.GrandTotal, Math.Round(totals.GrandTotal));
        Assert.Equal(totals.GrandTotal - totals.SubTotal, totals.RoundOff);
        Assert.True(Math.Abs(totals.RoundOff) <= 0.5m);
    }

    [Fact]
    public void WeighedLine_PricesFractionalKilograms()
    {
        // 250 g of farsan at 260/kg.
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[] { new Line { Quantity = 0.25m, UnitPrice = 260m, GstRate = 5m } },
            0m, isIntraState: true);

        Assert.Equal(65m, totals.Gross);
        Assert.Equal(65m, totals.SubTotal);
    }

    [Fact]
    public void LineDiscount_ReducesTaxableValueNotJustTheTotal()
    {
        var withoutDiscount = InvoiceCalculator.Compute(
            new IBillLineInput[] { new Line { UnitPrice = 100m, GstRate = 18m } }, 0m, true);

        var withDiscount = InvoiceCalculator.Compute(
            new IBillLineInput[]
            {
                new Line
                {
                    UnitPrice = 100m, GstRate = 18m,
                    DiscountType = DiscountType.Percent, DiscountValue = 10m,
                },
            },
            0m, true);

        Assert.Equal(10m, withDiscount.LineDiscountTotal);
        Assert.True(withDiscount.Taxable < withoutDiscount.Taxable);
        Assert.Equal(90m, withDiscount.SubTotal);
    }

    [Fact]
    public void GstDisabled_BillsThePlainAmountWithNoTax()
    {
        var lines = new IBillLineInput[]
        {
            new Line { Quantity = 3m, UnitPrice = 20m, GstRate = 5m },
            new Line { Quantity = 1m, UnitPrice = 85m, GstRate = 18m },
        };

        var totals = InvoiceCalculator.Compute(lines, 0m, isIntraState: true, applyGst: false);

        Assert.Equal(0m, totals.Cgst);
        Assert.Equal(0m, totals.Sgst);
        Assert.Equal(0m, totals.Igst);
        Assert.Equal(0m, totals.Cess);

        // Taxable collapses to the plain total, and the bill is simply the sum of the lines.
        Assert.Equal(145m, totals.Taxable);
        Assert.Equal(145m, totals.GrandTotal);
    }

    [Fact]
    public void GstDisabled_StillHonoursDiscountsAndRounding()
    {
        var lines = new IBillLineInput[]
        {
            new Line
            {
                Quantity = 2m, UnitPrice = 33.33m, GstRate = 18m,
                DiscountType = DiscountType.Percent, DiscountValue = 10m,
            },
        };

        var totals = InvoiceCalculator.Compute(lines, 0m, isIntraState: true, applyGst: false);

        // 66.66 less 10% = 59.99, rounded to 60 with a 0.01 round-off.
        Assert.Equal(6.67m, totals.LineDiscountTotal);
        Assert.Equal(59.99m, totals.SubTotal);
        Assert.Equal(60m, totals.GrandTotal);
        Assert.Equal(0.01m, totals.RoundOff);
        Assert.Equal(0m, totals.TotalGst);
    }

    [Fact]
    public void GstDisabled_IgnoresTheInterStateFlag()
    {
        var lines = new IBillLineInput[] { new Line { UnitPrice = 118m, GstRate = 18m } };

        var intra = InvoiceCalculator.Compute(lines, 0m, isIntraState: true, applyGst: false);
        var inter = InvoiceCalculator.Compute(lines, 0m, isIntraState: false, applyGst: false);

        Assert.Equal(intra.GrandTotal, inter.GrandTotal);
        Assert.Equal(0m, inter.Igst);
    }

    [Fact]
    public void InterStateBill_PutsEverythingInIgst()
    {
        var totals = InvoiceCalculator.Compute(
            new IBillLineInput[] { new Line { UnitPrice = 118m, GstRate = 18m } },
            0m, isIntraState: false);

        Assert.Equal(0m, totals.Cgst);
        Assert.Equal(0m, totals.Sgst);
        Assert.Equal(18m, totals.Igst);
    }

    [Fact]
    public void LineTotalsAlwaysReconcileToTheInvoiceSubTotal()
    {
        var lines = new IBillLineInput[]
        {
            new Line { Quantity = 7m, UnitPrice = 10m, GstRate = 5m },
            new Line { Quantity = 3m, UnitPrice = 52m, GstRate = 5m },
            new Line { Quantity = 1m, UnitPrice = 85m, GstRate = 18m },
            new Line { Quantity = 0.75m, UnitPrice = 260m, GstRate = 5m },
            new Line { Quantity = 12m, UnitPrice = 10m, GstRate = 18m, DiscountType = DiscountType.Percent, DiscountValue = 5m },
        };

        var totals = InvoiceCalculator.Compute(lines, billDiscountAmount: 17m, isIntraState: true);

        Assert.Equal(totals.SubTotal, totals.Lines.Sum(l => l.LineTotal));
        Assert.Equal(totals.Taxable, totals.Lines.Sum(l => l.Taxable));
        Assert.Equal(totals.Cgst, totals.Lines.Sum(l => l.Tax.Cgst));
        Assert.Equal(totals.Sgst, totals.Lines.Sum(l => l.Tax.Sgst));
    }
}
