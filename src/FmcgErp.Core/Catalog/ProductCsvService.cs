using System.Globalization;
using System.Text;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

public sealed record CsvImportResult(int Imported, int Updated, IReadOnlyList<string> Errors)
{
    public int Failed => Errors.Count;
}

public interface IProductCsvService
{
    /// <summary>
    /// Imports products from a CSV. Bad rows are reported and skipped rather than aborting the
    /// file — a single typo in a 2,000-line price list must not cost the whole import.
    /// </summary>
    Task<CsvImportResult> ImportAsync(int companyId, string csvPath, CancellationToken ct = default);

    Task ExportAsync(int companyId, string csvPath, CancellationToken ct = default);

    /// <summary>Writes a header-only file the owner can fill in.</summary>
    Task WriteTemplateAsync(string csvPath, CancellationToken ct = default);
}

public class ProductCsvService : IProductCsvService
{
    private const string ImportHeader =
        "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price";

    private const string ExportHeader =
        "Product Name,Internal Barcode,Manufacturer Barcode," +
        "Wholesale Price,Retail Price,Feriwala Price,Status";

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IInternalCodeService _internalCodes;

    public ProductCsvService(
        IDbContextFactory<AppDbContext> dbFactory, IInternalCodeService internalCodes)
    {
        _dbFactory = dbFactory;
        _internalCodes = internalCodes;
    }

    public async Task<CsvImportResult> ImportAsync(
        int companyId, string csvPath, CancellationToken ct = default)
    {
        var lines = await File.ReadAllLinesAsync(csvPath, ct);
        if (lines.Length == 0)
            return new CsvImportResult(0, 0, ["The file is empty."]);

        var errors = new List<string>();
        var imported = 0;
        var updated = 0;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var uom = await db.Uoms.FirstOrDefaultAsync(u => u.Code == "PCS", ct)
                  ?? await db.Uoms.FirstAsync(ct);

        // Skip the header only if it actually looks like one; a file that starts straight at
        // the data should not silently lose its first product.
        var start = LooksLikeHeader(lines[0]) ? 1 : 0;

        for (var i = start; i < lines.Length; i++)
        {
            var raw = lines[i];
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var rowNumber = i + 1;
            var cells = SplitCsvLine(raw);

            if (cells.Count < 2)
            {
                errors.Add($"Row {rowNumber}: expected at least a name and a barcode.");
                continue;
            }

            var name = cells[0].Trim();
            if (name.Length == 0)
            {
                errors.Add($"Row {rowNumber}: the product name is blank.");
                continue;
            }

            var barcode = cells[1].Trim();
            var wholesale = ParseMoney(cells, 2);
            var retail = ParseMoney(cells, 3);
            var feriwala = ParseMoney(cells, 4);

            if (retail <= 0m && wholesale <= 0m && feriwala <= 0m)
            {
                errors.Add($"Row {rowNumber}: '{name}' has no prices.");
                continue;
            }

            try
            {
                // A barcode already in the catalogue updates that product's prices rather than
                // creating a second copy of it.
                var existingId = barcode.Length == 0
                    ? null
                    : await db.ProductBarcodes
                        .Where(b => b.Barcode == barcode)
                        .Select(b => (int?)b.ProductId)
                        .FirstOrDefaultAsync(ct);

                if (existingId is int id)
                {
                    var product = await db.Products.FirstAsync(p => p.Id == id, ct);

                    if (product.CompanyId != companyId)
                    {
                        errors.Add($"Row {rowNumber}: barcode {barcode} belongs to another company.");
                        continue;
                    }

                    ApplyPrices(product, wholesale, retail, feriwala);
                    product.UpdatedAtUtc = DateTime.UtcNow;
                    updated++;
                }
                else
                {
                    var code = barcode.Length > 0
                        ? barcode
                        : await _internalCodes.NextAsync(db, companyId, ct);

                    var product = new Product
                    {
                        CompanyId = companyId,
                        Sku = await UniqueSkuAsync(db, companyId, code, ct),
                        Name = name,
                        SearchKey = SearchKeys.Normalize(name),
                        UomId = uom.Id,
                        IsPriceInclusiveOfTax = true,
                    };

                    ApplyPrices(product, wholesale, retail, feriwala);
                    product.Barcodes.Add(new ProductBarcode { Barcode = code, IsPrimary = true });

                    db.Products.Add(product);
                    imported++;
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                errors.Add($"Row {rowNumber}: {ex.Message}");
            }
        }

        return new CsvImportResult(imported, updated, errors);
    }

    public async Task ExportAsync(int companyId, string csvPath, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rows = await db.Products
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId)
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Name,
                Codes = p.Barcodes.Select(b => b.Barcode).ToList(),
                p.WholesalePrice,
                p.RetailPrice,
                p.FeriwalaPrice,
                p.IsActive,
            })
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine(ExportHeader);

        foreach (var row in rows)
        {
            // Generated codes and manufacturer codes live in the same table, told apart by the
            // INT- prefix, so the export can present them as separate columns.
            var internalCode = row.Codes.FirstOrDefault(
                c => c.StartsWith(InternalCodeService.Prefix, StringComparison.OrdinalIgnoreCase));
            var manufacturer = row.Codes.FirstOrDefault(
                c => !c.StartsWith(InternalCodeService.Prefix, StringComparison.OrdinalIgnoreCase));

            sb.AppendLine(string.Join(',',
                Escape(row.Name),
                Escape(internalCode ?? ""),
                Escape(manufacturer ?? ""),
                Money(row.WholesalePrice),
                Money(row.RetailPrice),
                Money(row.FeriwalaPrice),
                row.IsActive ? "Active" : "Disabled"));
        }

        await File.WriteAllTextAsync(csvPath, sb.ToString(), new UTF8Encoding(true), ct);
    }

    public async Task WriteTemplateAsync(string csvPath, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine(ImportHeader);
        sb.AppendLine("Lays 50g,890123456001,17,18,16");
        sb.AppendLine("Parle-G,890123456002,9,10,8");
        sb.AppendLine("Cadbury,890123456003,47,50,45");

        await File.WriteAllTextAsync(csvPath, sb.ToString(), new UTF8Encoding(true), ct);
    }

    /// <summary>
    /// A blank tier is left at zero rather than copied from another. Pricing falls back to
    /// retail at billing time, so a zero here means "not set", not "free".
    /// </summary>
    private static void ApplyPrices(
        Product product, decimal wholesale, decimal retail, decimal feriwala)
    {
        if (wholesale > 0m) product.WholesalePrice = wholesale;
        if (retail > 0m)
        {
            product.RetailPrice = retail;
            // MRP tracks retail unless it has been set higher by hand.
            if (product.Mrp < retail) product.Mrp = retail;
        }
        if (feriwala > 0m) product.FeriwalaPrice = feriwala;
    }

    private static async Task<string> UniqueSkuAsync(
        AppDbContext db, int companyId, string seed, CancellationToken ct)
    {
        var candidate = seed;
        var suffix = 1;

        while (await db.Products.AnyAsync(p => p.CompanyId == companyId && p.Sku == candidate, ct))
            candidate = $"{seed}-{suffix++}";

        return candidate;
    }

    private static bool LooksLikeHeader(string line) =>
        line.Contains("name", StringComparison.OrdinalIgnoreCase)
        && line.Contains("price", StringComparison.OrdinalIgnoreCase);

    private static decimal ParseMoney(IReadOnlyList<string> cells, int index)
    {
        if (index >= cells.Count) return 0m;

        // Tolerate "₹17", "17.50", " 17 " and thousands separators from a spreadsheet.
        var text = cells[index]
            .Replace("₹", "")
            .Replace(",", "")
            .Trim();

        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
               && value > 0m
            ? value
            : 0m;
    }

    /// <summary>Minimal CSV reader that understands quoted fields and doubled quotes.</summary>
    private static List<string> SplitCsvLine(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else inQuotes = false;
                }
                else current.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',')
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else current.Append(ch);
        }

        cells.Add(current.ToString());
        return cells;
    }

    private static string Escape(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    private static string Money(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);
}
