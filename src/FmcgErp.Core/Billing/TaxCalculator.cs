using FmcgErp.Domain;

namespace FmcgErp.Core.Billing;

/// <summary>GST split for a single amount.</summary>
public readonly record struct TaxBreakup(
    decimal Taxable,
    decimal Cgst,
    decimal Sgst,
    decimal Igst,
    decimal Cess,
    decimal Total)
{
    public decimal TotalGst => Cgst + Sgst + Igst;

    public static TaxBreakup operator +(TaxBreakup a, TaxBreakup b) => new(
        a.Taxable + b.Taxable,
        a.Cgst + b.Cgst,
        a.Sgst + b.Sgst,
        a.Igst + b.Igst,
        a.Cess + b.Cess,
        a.Total + b.Total);
}

public static class TaxCalculator
{
    /// <summary>
    /// Splits a net (post-discount) amount into taxable value and GST components.
    /// </summary>
    /// <param name="netAmount">Amount after all discounts.</param>
    /// <param name="gstRate">Total GST percentage, e.g. 18.</param>
    /// <param name="cessRate">Compensation cess percentage, e.g. 12 on aerated drinks.</param>
    /// <param name="priceIncludesTax">
    /// True for MRP-style pricing, where <paramref name="netAmount"/> already contains the tax
    /// and the taxable value is back-calculated out of it.
    /// </param>
    /// <param name="isIntraState">True charges CGST+SGST; false charges IGST.</param>
    public static TaxBreakup Split(
        decimal netAmount,
        decimal gstRate,
        decimal cessRate,
        bool priceIncludesTax,
        bool isIntraState)
    {
        if (gstRate < 0) throw new ArgumentOutOfRangeException(nameof(gstRate));
        if (cessRate < 0) throw new ArgumentOutOfRangeException(nameof(cessRate));

        decimal taxable, totalGst, cess;

        if (priceIncludesTax)
        {
            // Derive the tax out of the gross, then define taxable as the remainder. Doing it in
            // this order guarantees taxable + gst + cess adds back to netAmount exactly, so an
            // MRP bill never lands a paisa off what the customer was quoted.
            var rawTaxable = netAmount * 100m / (100m + gstRate + cessRate);
            totalGst = Money.Round(rawTaxable * gstRate / 100m);
            cess = Money.Round(rawTaxable * cessRate / 100m);
            taxable = Money.Round(netAmount) - totalGst - cess;
        }
        else
        {
            taxable = Money.Round(netAmount);
            totalGst = Money.Round(taxable * gstRate / 100m);
            cess = Money.Round(taxable * cessRate / 100m);
        }

        decimal cgst = 0m, sgst = 0m, igst = 0m;
        if (isIntraState)
        {
            // Halve once and give the remainder to SGST so the two halves always re-sum to
            // totalGst even on odd paisa amounts.
            cgst = Money.Round(totalGst / 2m);
            sgst = totalGst - cgst;
        }
        else
        {
            igst = totalGst;
        }

        return new TaxBreakup(taxable, cgst, sgst, igst, cess, taxable + totalGst + cess);
    }

    /// <summary>Applies a line discount to a gross amount, clamped to the range [0, gross].</summary>
    public static decimal ComputeDiscount(decimal grossAmount, DiscountType type, decimal value)
    {
        var discount = type switch
        {
            DiscountType.Percent => Money.Round(grossAmount * value / 100m),
            DiscountType.Amount => Money.Round(value),
            _ => 0m,
        };

        return Math.Clamp(discount, 0m, Money.Round(grossAmount));
    }
}
