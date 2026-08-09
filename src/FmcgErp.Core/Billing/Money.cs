namespace FmcgErp.Core.Billing;

/// <summary>
/// Rounding helpers for currency. Everything here rounds half away from zero, which is the
/// Indian trade convention — .NET's <see cref="Math.Round(decimal,int)"/> defaults to banker's
/// rounding and would round 0.125 down to 0.12, so never call it directly on money.
/// </summary>
public static class Money
{
    /// <summary>Rounds to paisa (2 decimals), half away from zero.</summary>
    public static decimal Round(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Rounds to the nearest whole rupee, half away from zero.</summary>
    public static decimal RoundToRupee(decimal value) =>
        Math.Round(value, 0, MidpointRounding.AwayFromZero);

    /// <summary>Rounds a quantity to the given precision (3 decimals for weighed goods).</summary>
    public static decimal RoundQuantity(decimal value, int precision) =>
        Math.Round(value, precision, MidpointRounding.AwayFromZero);
}
