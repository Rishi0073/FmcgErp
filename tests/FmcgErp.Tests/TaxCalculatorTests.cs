using FmcgErp.Core.Billing;
using FmcgErp.Domain;

namespace FmcgErp.Tests;

public class TaxCalculatorTests
{
    [Fact]
    public void InclusivePrice_BacksTaxOutOfMrp()
    {
        var tax = TaxCalculator.Split(118m, gstRate: 18m, cessRate: 0m,
            priceIncludesTax: true, isIntraState: true);

        Assert.Equal(100m, tax.Taxable);
        Assert.Equal(9m, tax.Cgst);
        Assert.Equal(9m, tax.Sgst);
        Assert.Equal(0m, tax.Igst);
        Assert.Equal(118m, tax.Total);
    }

    [Fact]
    public void ExclusivePrice_AddsTaxOnTop()
    {
        var tax = TaxCalculator.Split(100m, gstRate: 18m, cessRate: 0m,
            priceIncludesTax: false, isIntraState: true);

        Assert.Equal(100m, tax.Taxable);
        Assert.Equal(9m, tax.Cgst);
        Assert.Equal(9m, tax.Sgst);
        Assert.Equal(118m, tax.Total);
    }

    [Fact]
    public void InterState_ChargesIgstOnly()
    {
        var tax = TaxCalculator.Split(118m, 18m, 0m, priceIncludesTax: true, isIntraState: false);

        Assert.Equal(0m, tax.Cgst);
        Assert.Equal(0m, tax.Sgst);
        Assert.Equal(18m, tax.Igst);
        Assert.Equal(100m, tax.Taxable);
    }

    /// <summary>
    /// The whole point of the inclusive path: an MRP bill must total exactly the printed MRP,
    /// never a paisa either side of it, whatever the rate.
    /// </summary>
    [Theory]
    [InlineData(10, 5)]
    [InlineData(10, 18)]
    [InlineData(20, 12)]
    [InlineData(52, 5)]
    [InlineData(85, 18)]
    [InlineData(7.5, 28)]
    [InlineData(999.99, 18)]
    [InlineData(1, 5)]
    public void InclusivePrice_ComponentsAlwaysReAddToTheMrp(decimal mrp, decimal gstRate)
    {
        var tax = TaxCalculator.Split(mrp, gstRate, 0m, priceIncludesTax: true, isIntraState: true);

        Assert.Equal(mrp, tax.Total);
        Assert.Equal(mrp, tax.Taxable + tax.Cgst + tax.Sgst + tax.Cess);
    }

    [Fact]
    public void CgstAndSgstHalvesAlwaysReSumToTotalGst()
    {
        // 0.47 cannot be halved evenly; the remainder must land on SGST rather than vanish.
        var tax = TaxCalculator.Split(9.87m, 5m, 0m, priceIncludesTax: false, isIntraState: true);

        Assert.Equal(tax.Cgst + tax.Sgst, tax.TotalGst);
        Assert.Equal(Math.Round(9.87m * 0.05m, 2, MidpointRounding.AwayFromZero), tax.TotalGst);
    }

    [Fact]
    public void Cess_IsChargedAlongsideGst()
    {
        var tax = TaxCalculator.Split(140m, gstRate: 28m, cessRate: 12m,
            priceIncludesTax: true, isIntraState: true);

        Assert.Equal(100m, tax.Taxable);
        Assert.Equal(28m, tax.TotalGst);
        Assert.Equal(12m, tax.Cess);
        Assert.Equal(140m, tax.Total);
    }

    [Fact]
    public void ZeroRatedGoods_ProduceNoTax()
    {
        var tax = TaxCalculator.Split(50m, 0m, 0m, priceIncludesTax: true, isIntraState: true);

        Assert.Equal(50m, tax.Taxable);
        Assert.Equal(0m, tax.TotalGst);
        Assert.Equal(50m, tax.Total);
    }

    [Theory]
    [InlineData(DiscountType.Percent, 10, 10)]
    [InlineData(DiscountType.Amount, 15, 15)]
    [InlineData(DiscountType.None, 50, 0)]
    public void Discount_IsComputedByType(DiscountType type, decimal value, decimal expected)
    {
        Assert.Equal(expected, TaxCalculator.ComputeDiscount(100m, type, value));
    }

    [Fact]
    public void Discount_CannotExceedTheLineValue()
    {
        Assert.Equal(100m, TaxCalculator.ComputeDiscount(100m, DiscountType.Amount, 500m));
        Assert.Equal(0m, TaxCalculator.ComputeDiscount(100m, DiscountType.Amount, -20m));
    }

    [Fact]
    public void MoneyRounding_GoesHalfAwayFromZero_NotBankers()
    {
        // Math.Round's default would give 0.12 here and quietly under-bill.
        Assert.Equal(0.13m, Money.Round(0.125m));
        Assert.Equal(0.14m, Money.Round(0.135m));
        Assert.Equal(3m, Money.RoundToRupee(2.5m));
    }
}
