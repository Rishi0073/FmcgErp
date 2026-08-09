using FmcgErp.Domain;

namespace FmcgErp.Core.Billing;

/// <summary>
/// The shape the calculator needs from a bill line. The POS view-model implements this directly
/// so the same maths runs live on screen and again when the invoice is persisted.
/// </summary>
public interface IBillLineInput
{
    decimal Quantity { get; }
    decimal UnitPrice { get; }
    DiscountType DiscountType { get; }
    decimal DiscountValue { get; }
    decimal GstRate { get; }
    decimal CessRate { get; }
    bool IsPriceInclusiveOfTax { get; }
}

public sealed record BillLineResult(
    decimal Gross,
    decimal LineDiscount,
    decimal BillDiscountShare,
    TaxBreakup Tax)
{
    public decimal Taxable => Tax.Taxable;
    public decimal LineTotal => Tax.Total;
}

public sealed record InvoiceTotals(
    IReadOnlyList<BillLineResult> Lines,
    decimal Gross,
    decimal LineDiscountTotal,
    decimal BillDiscountAmount,
    decimal Taxable,
    decimal Cgst,
    decimal Sgst,
    decimal Igst,
    decimal Cess,
    decimal SubTotal,
    decimal RoundOff,
    decimal GrandTotal)
{
    public decimal TotalGst => Cgst + Sgst + Igst;
    public decimal TotalDiscount => LineDiscountTotal + BillDiscountAmount;

    public static InvoiceTotals Empty { get; } = new(
        Array.Empty<BillLineResult>(), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

public static class InvoiceCalculator
{
    /// <summary>
    /// Prices a whole bill. A bill-level discount is spread across the lines in proportion to
    /// their net value before tax is worked out, so each HSN keeps the correct taxable value on
    /// the GST return rather than the discount landing arbitrarily on one line.
    /// </summary>
    /// <param name="applyGst">
    /// False for a business that is not GST registered. Every line is then priced at its plain
    /// amount with no tax split, and the taxable value simply equals the total.
    /// </param>
    public static InvoiceTotals Compute(
        IReadOnlyList<IBillLineInput> lines,
        decimal billDiscountAmount,
        bool isIntraState,
        bool applyGst = true)
    {
        if (lines.Count == 0) return InvoiceTotals.Empty;

        var grossPerLine = new decimal[lines.Count];
        var lineDiscountPerLine = new decimal[lines.Count];
        var netPerLine = new decimal[lines.Count];
        decimal netSum = 0m;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var gross = Money.Round(line.Quantity * line.UnitPrice);
            var discount = TaxCalculator.ComputeDiscount(gross, line.DiscountType, line.DiscountValue);

            grossPerLine[i] = gross;
            lineDiscountPerLine[i] = discount;
            netPerLine[i] = gross - discount;
            netSum += netPerLine[i];
        }

        var billDiscount = Math.Clamp(Money.Round(billDiscountAmount), 0m, netSum);
        var shares = DistributeProportionally(billDiscount, netPerLine, netSum);

        var results = new List<BillLineResult>(lines.Count);
        var totals = new TaxBreakup();

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var net = netPerLine[i] - shares[i];

            // Zeroing the rates rather than branching keeps one code path: at 0% the inclusive
            // split returns the net amount as taxable with no tax, which is exactly a tax-free bill.
            var tax = applyGst
                ? TaxCalculator.Split(
                    net, line.GstRate, line.CessRate, line.IsPriceInclusiveOfTax, isIntraState)
                : TaxCalculator.Split(net, 0m, 0m, priceIncludesTax: true, isIntraState);

            results.Add(new BillLineResult(grossPerLine[i], lineDiscountPerLine[i], shares[i], tax));
            totals += tax;
        }

        var subTotal = totals.Total;
        var grandTotal = Money.RoundToRupee(subTotal);

        return new InvoiceTotals(
            Lines: results,
            Gross: grossPerLine.Sum(),
            LineDiscountTotal: lineDiscountPerLine.Sum(),
            BillDiscountAmount: billDiscount,
            Taxable: totals.Taxable,
            Cgst: totals.Cgst,
            Sgst: totals.Sgst,
            Igst: totals.Igst,
            Cess: totals.Cess,
            SubTotal: subTotal,
            RoundOff: grandTotal - subTotal,
            GrandTotal: grandTotal);
    }

    /// <summary>
    /// Splits <paramref name="amount"/> across weights, giving every rounding remainder to the
    /// largest weight so the shares always add back to exactly <paramref name="amount"/>.
    /// </summary>
    private static decimal[] DistributeProportionally(decimal amount, decimal[] weights, decimal weightSum)
    {
        var shares = new decimal[weights.Length];
        if (amount <= 0m || weightSum <= 0m) return shares;

        decimal allocated = 0m;
        var largestIndex = 0;

        for (var i = 0; i < weights.Length; i++)
        {
            shares[i] = Money.Round(amount * weights[i] / weightSum);
            allocated += shares[i];
            if (weights[i] > weights[largestIndex]) largestIndex = i;
        }

        shares[largestIndex] += amount - allocated;
        return shares;
    }
}
