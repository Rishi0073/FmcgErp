using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Billing;

public interface INumberSeriesService
{
    Task<string> NextAsync(AppDbContext db, int companyId, string documentType, DateTime date,
        CancellationToken ct = default);
}

public class NumberSeriesService : INumberSeriesService
{
    private static readonly Dictionary<string, string> DefaultPrefixes = new()
    {
        ["SalesInvoice"] = "INV",
        ["SalesReturn"] = "SR",
        ["Receipt"] = "RCP",
        ["IncomeVoucher"] = "INC",
        ["ExpenseVoucher"] = "EXP",
        ["Purchase"] = "PUR",
        ["PurchaseReturn"] = "PR",
        ["FeriwalaIssue"] = "FI",
        ["FeriwalaSettlement"] = "FS",
    };

    /// <summary>
    /// Reserves the next document number. The caller must already be inside a transaction —
    /// the row update and the document insert have to commit together, otherwise a crash between
    /// them burns a number and leaves a gap the GST auditor will ask about.
    /// </summary>
    public async Task<string> NextAsync(AppDbContext db, int companyId, string documentType,
        DateTime date, CancellationToken ct = default)
    {
        var fy = FinancialYear.For(date);

        var series = await db.NumberSeries.FirstOrDefaultAsync(
            s => s.CompanyId == companyId && s.DocumentType == documentType && s.FinancialYear == fy,
            ct);

        if (series is null)
        {
            series = new NumberSeries
            {
                CompanyId = companyId,
                DocumentType = documentType,
                FinancialYear = fy,
                Prefix = DefaultPrefixes.TryGetValue(documentType, out var p) ? p : "DOC",
                NextNumber = 1,
                PadWidth = 5,
            };
            db.NumberSeries.Add(series);
        }

        var number = series.NextNumber;
        series.NextNumber++;
        await db.SaveChangesAsync(ct);

        return $"{series.Prefix}/{fy}/{number.ToString().PadLeft(series.PadWidth, '0')}";
    }
}
