namespace FmcgErp.Core.Billing;

/// <summary>Indian financial year runs 1 April to 31 March and is labelled like "2026-27".</summary>
public static class FinancialYear
{
    public static string For(DateTime date)
    {
        var startYear = date.Month >= 4 ? date.Year : date.Year - 1;
        return $"{startYear}-{(startYear + 1) % 100:00}";
    }

    public static (DateTime Start, DateTime End) Range(string financialYear)
    {
        var startYear = int.Parse(financialYear.Split('-')[0]);
        return (new DateTime(startYear, 4, 1), new DateTime(startYear + 1, 3, 31, 23, 59, 59));
    }
}
