using System.Globalization;
using System.Text;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

public enum CsvAction
{
    New,
    Update,
    Skip,
    Error,
}

/// <summary>What one CSV row will do, worked out before anything is written.</summary>
public sealed class CsvRowPlan
{
    public int RowNumber { get; init; }
    public string Name { get; set; } = "";
    public string? Barcode { get; set; }
    public int? InternalNumber { get; set; }
    public decimal Wholesale { get; set; }
    public decimal Retail { get; set; }
    public decimal Feriwala { get; set; }

    public CsvAction Action { get; set; } = CsvAction.New;
    public string? Message { get; set; }

    /// <summary>Set when the row matches an existing product.</summary>
    public int? ExistingProductId { get; set; }

    public string ActionLabel => Action switch
    {
        CsvAction.New => "New",
        CsvAction.Update => "Update",
        CsvAction.Skip => "Skip",
        _ => "Error",
    };
}

public sealed record CsvImportResult(int Imported, int Updated, IReadOnlyList<string> Errors)
{
    public int Failed => Errors.Count;
}

public interface IProductCsvService
{
    /// <summary>
    /// Works out what the file would do without touching anything, so the owner can look before
    /// a price list overwrites their catalogue.
    /// </summary>
    Task<IReadOnlyList<CsvRowPlan>> PreviewAsync(
        int companyId, string csvPath, CancellationToken ct = default);

    /// <summary>Applies a reviewed plan. Rows marked Skip or Error are left alone.</summary>
    Task<CsvImportResult> ApplyAsync(
        int companyId, IReadOnlyList<CsvRowPlan> plans, CancellationToken ct = default);

    Task ExportAsync(int companyId, string csvPath, CancellationToken ct = default);

    Task WriteTemplateAsync(string csvPath, CancellationToken ct = default);
}

public class ProductCsvService : IProductCsvService
{
    private const string ImportHeader =
        "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number";

    private const string ExportHeader =
        "Product Name,Manufacturer Barcode,All Barcodes,Internal Search Number," +
        "Wholesale Price,Retail Price,Feriwala Price,Status";

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IInternalNumberService _internalNumbers;

    public ProductCsvService(
        IDbContextFactory<AppDbContext> dbFactory, IInternalNumberService internalNumbers)
    {
        _dbFactory = dbFactory;
        _internalNumbers = internalNumbers;
    }

    public async Task<IReadOnlyList<CsvRowPlan>> PreviewAsync(
        int companyId, string csvPath, CancellationToken ct = default)
    {
        var lines = await File.ReadAllLinesAsync(csvPath, ct);
        if (lines.Length == 0)
        {
            return [new CsvRowPlan
            {
                RowNumber = 1, Action = CsvAction.Error, Message = "The file is empty.",
            }];
        }

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var plans = new List<CsvRowPlan>();
        var start = LooksLikeHeader(lines[0]) ? 1 : 0;

        // Numbers claimed earlier in this same file, so two new rows cannot both take number 1.
        var claimedNumbers = new HashSet<int>();
        var claimedBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = start; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;

            var cells = SplitCsvLine(lines[i]);
            var plan = new CsvRowPlan { RowNumber = i + 1 };

            if (cells.Count < 2)
            {
                plan.Action = CsvAction.Error;
                plan.Message = "Expected at least a name and a barcode column.";
                plans.Add(plan);
                continue;
            }

            plan.Name = cells[0].Trim();
            plan.Barcode = cells[1].Trim();
            plan.Wholesale = ParseMoney(cells, 2);
            plan.Retail = ParseMoney(cells, 3);
            plan.Feriwala = ParseMoney(cells, 4);
            plan.InternalNumber = ParseNumber(cells, 5);

            if (plan.Name.Length == 0)
            {
                plan.Action = CsvAction.Error;
                plan.Message = "The product name is blank.";
                plans.Add(plan);
                continue;
            }

            if (plan.Wholesale <= 0m && plan.Retail <= 0m && plan.Feriwala <= 0m)
            {
                plan.Action = CsvAction.Skip;
                plan.Message = "No prices given, so nothing would change.";
                plans.Add(plan);
                continue;
            }

            // Match on barcode first, then on internal number, then on name.
            var existing = await MatchAsync(db, companyId, plan, ct);

            if (existing is not null)
            {
                plan.ExistingProductId = existing.Id;
                plan.Action = CsvAction.Update;
                plan.Message = $"Updates prices on '{existing.Name}'.";

                // A barcode and an Internal Search Number are alternatives, never both. A
                // supplier's price list often carries a number column it filled in for its own
                // reasons; honouring it here would give a scannable product a second identifier
                // to keep unique and burn a short number the loose goods need. Prices still
                // update — only the number is ignored, and the preview says so.
                var alreadyScannable = await db.ProductBarcodes
                    .AnyAsync(b => b.ProductId == existing.Id, ct);

                if (alreadyScannable && plan.InternalNumber is not null)
                {
                    plan.InternalNumber = null;
                    plan.Message = $"Updates prices on '{existing.Name}'. " +
                                   "It is found by its barcode, so the number column is ignored.";
                }

                if (plan.InternalNumber is int wanted && wanted != existing.InternalNumber)
                {
                    var holder = await db.Products
                        .Where(p => p.CompanyId == companyId && p.InternalNumber == wanted
                                    && p.Id != existing.Id)
                        .Select(p => p.Name)
                        .FirstOrDefaultAsync(ct);

                    if (holder is not null || !claimedNumbers.Add(wanted))
                    {
                        plan.Action = CsvAction.Error;
                        plan.Message =
                            $"Internal Search Number {wanted} is already assigned to " +
                            $"{holder ?? "another row in this file"}.";
                    }
                }

                plans.Add(plan);
                continue;
            }

            // New product. A barcode identifies it; without one it needs a number.
            if (plan.Barcode is { Length: > 0 } code)
            {
                if (!claimedBarcodes.Add(code))
                {
                    plan.Action = CsvAction.Error;
                    plan.Message = $"Barcode {code} appears twice in this file.";
                    plans.Add(plan);
                    continue;
                }

                plan.InternalNumber = null;
                plan.Action = CsvAction.New;
                plan.Message = "Creates a new product.";
                plans.Add(plan);
                continue;
            }

            var number = plan.InternalNumber;
            if (number is int chosen)
            {
                var holder = await db.Products
                    .Where(p => p.CompanyId == companyId && p.InternalNumber == chosen)
                    .Select(p => p.Name)
                    .FirstOrDefaultAsync(ct);

                if (holder is not null || !claimedNumbers.Add(chosen))
                {
                    plan.Action = CsvAction.Error;
                    plan.Message =
                        $"Internal Search Number {chosen} is already assigned to " +
                        $"{holder ?? "another row in this file"}.";
                    plans.Add(plan);
                    continue;
                }
            }
            else
            {
                // Lowest free number, skipping any this file has already spoken for.
                var next = await _internalNumbers.NextAvailableAsync(db, companyId, ct);
                while (!claimedNumbers.Add(next)) next++;
                plan.InternalNumber = next;
            }

            plan.Action = CsvAction.New;
            plan.Message = $"Creates a new product with Internal Search Number {plan.InternalNumber}.";
            plans.Add(plan);
        }

        return plans;
    }

    public async Task<CsvImportResult> ApplyAsync(
        int companyId, IReadOnlyList<CsvRowPlan> plans, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var uom = await db.Uoms.FirstOrDefaultAsync(u => u.Code == "PCS", ct)
                  ?? await db.Uoms.FirstAsync(ct);

        var errors = new List<string>();
        var imported = 0;
        var updated = 0;

        foreach (var plan in plans)
        {
            if (plan.Action is CsvAction.Skip or CsvAction.Error)
            {
                if (plan.Action == CsvAction.Error)
                    errors.Add($"Row {plan.RowNumber}: {plan.Message}");
                continue;
            }

            try
            {
                if (plan.ExistingProductId is int id)
                {
                    var product = await db.Products.FirstAsync(p => p.Id == id, ct);
                    ApplyPrices(product, plan);

                    if (plan.InternalNumber is int number && product.InternalNumber != number)
                        product.InternalNumber = number;

                    product.UpdatedAtUtc = DateTime.UtcNow;
                    updated++;
                }
                else
                {
                    var hasBarcode = plan.Barcode is { Length: > 0 };

                    var product = new Product
                    {
                        CompanyId = companyId,
                        Sku = await UniqueSkuAsync(db, companyId,
                            hasBarcode ? plan.Barcode! : $"ITEM-{plan.InternalNumber}", ct),
                        Name = plan.Name,
                        SearchKey = SearchKeys.Normalize(plan.Name),
                        InternalNumber = hasBarcode ? null : plan.InternalNumber,
                        UomId = uom.Id,
                        IsPriceInclusiveOfTax = true,
                    };

                    ApplyPrices(product, plan);

                    if (hasBarcode)
                    {
                        product.Barcodes.Add(new ProductBarcode
                        {
                            Barcode = plan.Barcode!,
                            IsPrimary = true,
                        });
                    }

                    db.Products.Add(product);
                    imported++;
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                errors.Add($"Row {plan.RowNumber}: {ex.Message}");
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
                Codes = p.Barcodes.OrderByDescending(b => b.IsPrimary)
                    .Select(b => b.Barcode).ToList(),
                p.InternalNumber,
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
            // Primary barcode on its own for a straight re-import, plus every code the product
            // answers to, so nothing is lost in a round trip.
            sb.AppendLine(string.Join(',',
                Escape(row.Name),
                Escape(row.Codes.FirstOrDefault() ?? ""),
                Escape(string.Join(" | ", row.Codes)),
                row.InternalNumber?.ToString() ?? "",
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
        sb.AppendLine("Lays 50g,890123456001,17,18,16,");
        sb.AppendLine("Parle-G,890123456002,9,10,8,");
        sb.AppendLine("Local Mixture,,,25,20,1");

        await File.WriteAllTextAsync(csvPath, sb.ToString(), new UTF8Encoding(true), ct);
    }

    /// <summary>
    /// Barcode identifies a row, otherwise the name does.
    ///
    /// Deliberately not matched on the Internal Search Number: a row naming a different product
    /// while quoting a number someone else holds is a mistake to report, not a licence to
    /// overwrite whoever owns that number.
    /// </summary>
    private static async Task<Product?> MatchAsync(
        AppDbContext db, int companyId, CsvRowPlan plan, CancellationToken ct)
    {
        if (plan.Barcode is { Length: > 0 } code)
        {
            var byBarcode = await db.ProductBarcodes
                .Where(b => b.Barcode == code && b.Product!.CompanyId == companyId)
                .Select(b => b.Product!)
                .FirstOrDefaultAsync(ct);

            if (byBarcode is not null) return byBarcode;
        }

        var key = SearchKeys.Normalize(plan.Name);
        return await db.Products
            .FirstOrDefaultAsync(p => p.CompanyId == companyId && p.SearchKey == key, ct);
    }

    /// <summary>
    /// A blank tier is left as it was rather than zeroed. A price list that only quotes wholesale
    /// must not wipe the retail price off every line it touches.
    /// </summary>
    private static void ApplyPrices(Product product, CsvRowPlan plan)
    {
        if (plan.Wholesale > 0m) product.WholesalePrice = plan.Wholesale;
        if (plan.Feriwala > 0m) product.FeriwalaPrice = plan.Feriwala;

        if (plan.Retail > 0m)
        {
            product.RetailPrice = plan.Retail;
            if (product.Mrp < plan.Retail) product.Mrp = plan.Retail;
        }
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

        // Keep only what makes a number. Spreadsheets and exports throw in currency symbols,
        // thousands separators, stray spaces and occasionally a mis-encoded rupee sign, and any
        // of those silently becoming a zero price would be far worse than being lenient here.
        var text = new string(cells[index].Where(c => char.IsDigit(c) || c == '.').ToArray());

        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
               && value > 0m
            ? value
            : 0m;
    }

    private static int? ParseNumber(IReadOnlyList<string> cells, int index)
    {
        if (index >= cells.Count) return null;

        var text = cells[index].Trim();
        return int.TryParse(text, out var value) && value > 0 ? value : null;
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
