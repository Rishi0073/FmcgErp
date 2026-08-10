using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

public interface IInternalCodeService
{
    /// <summary>Allocates the next unused internal code, e.g. <c>INT-000001</c>.</summary>
    Task<string> NextAsync(AppDbContext db, int companyId, CancellationToken ct = default);
}

/// <summary>
/// Mints scannable codes for products the manufacturer never barcoded — loose goods, local
/// brands, anything repacked in the shop. The code is stored as an ordinary barcode row, so a
/// printed label scans through exactly the same lookup as a printed EAN and nothing downstream
/// needs to know the difference.
/// </summary>
public class InternalCodeService : IInternalCodeService
{
    public const string Prefix = "INT-";
    private const string SeriesKey = "InternalBarcode";

    public async Task<string> NextAsync(AppDbContext db, int companyId,
        CancellationToken ct = default)
    {
        // Internal codes are not a financial document, so they sit outside the financial year —
        // one continuous run for the life of the company.
        var series = await db.NumberSeries.FirstOrDefaultAsync(
            s => s.CompanyId == companyId && s.DocumentType == SeriesKey, ct);

        if (series is null)
        {
            series = new NumberSeries
            {
                CompanyId = companyId,
                DocumentType = SeriesKey,
                FinancialYear = "",
                Prefix = Prefix,
                NextNumber = 1,
                PadWidth = 6,
            };
            db.NumberSeries.Add(series);
        }

        // Skip past anything already taken. A code can exist without the counter knowing about
        // it if a product was imported, so never hand out a duplicate on the strength of the
        // counter alone — the barcode column is uniquely indexed and would throw on save.
        string code;
        do
        {
            code = Prefix + series.NextNumber.ToString().PadLeft(series.PadWidth, '0');
            series.NextNumber++;
        }
        while (await db.ProductBarcodes.AnyAsync(b => b.Barcode == code, ct));

        await db.SaveChangesAsync(ct);
        return code;
    }
}
