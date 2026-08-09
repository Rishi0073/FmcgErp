namespace FmcgErp.Printing;

/// <summary>
/// Spells an amount the Indian way — lakh and crore rather than million and billion — because
/// that is what "Amount in words" has to read on a GST invoice.
/// </summary>
public static class NumberToWords
{
    private static readonly string[] Ones =
    [
        "", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten",
        "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen",
        "Eighteen", "Nineteen"
    ];

    private static readonly string[] Tens =
    [
        "", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"
    ];

    public static string Rupees(decimal amount)
    {
        var negative = amount < 0m;
        amount = Math.Abs(amount);

        var whole = (long)decimal.Truncate(amount);
        var paise = (int)Math.Round((amount - whole) * 100m, MidpointRounding.AwayFromZero);

        // Rounding the paise can tip 99.999 over into the next rupee.
        if (paise == 100) { whole++; paise = 0; }

        var text = whole == 0 ? "Zero" : Convert(whole);
        var result = $"Rupees {text}";

        if (paise > 0) result += $" and {Convert(paise)} Paise";

        return (negative ? "Minus " : "") + result + " Only";
    }

    private static string Convert(long number)
    {
        if (number < 20) return Ones[number];
        if (number < 100)
            return Tens[number / 10] + (number % 10 > 0 ? " " + Ones[number % 10] : "");
        if (number < 1_000)
            return Ones[number / 100] + " Hundred" + (number % 100 > 0 ? " " + Convert(number % 100) : "");
        if (number < 100_000)
            return Convert(number / 1_000) + " Thousand" + (number % 1_000 > 0 ? " " + Convert(number % 1_000) : "");
        if (number < 10_000_000)
            return Convert(number / 100_000) + " Lakh" + (number % 100_000 > 0 ? " " + Convert(number % 100_000) : "");

        return Convert(number / 10_000_000) + " Crore"
               + (number % 10_000_000 > 0 ? " " + Convert(number % 10_000_000) : "");
    }
}
