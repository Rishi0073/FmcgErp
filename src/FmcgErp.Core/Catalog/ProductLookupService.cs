using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

/// <summary>Flattened product row shaped for the billing screen.</summary>
public sealed class ProductLookup
{
    public int Id { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string? NameTamil { get; init; }
    public string? NameHindi { get; init; }
    public string? Barcode { get; init; }
    public int? InternalNumber { get; init; }
    public string? BrandName { get; init; }
    public string? CategoryName { get; init; }
    public string? HsnCode { get; init; }
    public decimal GstRate { get; init; }
    public decimal CessRate { get; init; }
    public string UomCode { get; init; } = "PCS";
    public int UomPrecision { get; init; }
    public bool IsWeighed { get; init; }
    public decimal PurchasePrice { get; init; }
    public decimal Mrp { get; init; }
    public decimal RetailPrice { get; init; }
    public decimal WholesalePrice { get; init; }
    public decimal FeriwalaPrice { get; init; }
    public bool IsPriceInclusiveOfTax { get; init; }
    public decimal StockOnHand { get; init; }

    /// <summary>Quantity a single scan of the matched barcode should add (1 for a loose pouch).</summary>
    public decimal QuantityPerScan { get; init; } = 1m;

    /// <summary>Full path to the product's photo, for the Visual Quick Billing tile. Null shows a placeholder.</summary>
    public string? ImagePath { get; init; }
}

public interface IProductLookupService
{
    Task<ProductLookup?> FindByBarcodeAsync(int companyId, int warehouseId, string barcode,
        CancellationToken ct = default);

    Task<IReadOnlyList<ProductLookup>> SearchAsync(int companyId, int warehouseId, string query,
        int limit = 40, CancellationToken ct = default);

    Task<ProductLookup?> GetByIdAsync(int companyId, int warehouseId, int productId,
        CancellationToken ct = default);

    /// <summary>
    /// Products for the Visual Quick Billing grid — everything, or just the no-barcode goods the
    /// mode exists for, optionally narrowed to one category or one set of ids (favourites).
    /// </summary>
    Task<IReadOnlyList<ProductLookup>> BrowseAsync(int companyId, int warehouseId,
        bool noBarcodeOnly, int? categoryId, IReadOnlyCollection<int>? restrictToIds,
        int limit = 300, CancellationToken ct = default);
}

public class ProductLookupService : IProductLookupService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public ProductLookupService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task<ProductLookup?> FindByBarcodeAsync(int companyId, int warehouseId,
        string barcode, CancellationToken ct = default)
    {
        barcode = barcode.Trim();
        if (barcode.Length == 0) return null;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var match = await db.ProductBarcodes
            .Where(bc => bc.Barcode == barcode && bc.Product!.CompanyId == companyId
                         && bc.Product.IsActive)
            .Select(bc => new { bc.ProductId, bc.QuantityPerScan, bc.Barcode })
            .FirstOrDefaultAsync(ct);

        if (match is null)
        {
            // A short all-digit entry is the counter typing an Internal Search Number rather
            // than a scanner firing: a real barcode is 8 digits or more.
            if (barcode.Length <= 6 && int.TryParse(barcode, out var number) && number > 0)
            {
                var byNumber = await Project(db, companyId, warehouseId)
                    .FirstOrDefaultAsync(p => p.InternalNumber == number, ct);

                if (byNumber is not null) return byNumber;
            }

            // Some shops key the SKU into the same box as the scanner, so fall back to it.
            return await Project(db, companyId, warehouseId)
                .FirstOrDefaultAsync(p => p.Sku == barcode, ct);
        }

        var product = await Project(db, companyId, warehouseId)
            .FirstOrDefaultAsync(p => p.Id == match.ProductId, ct);

        if (product is null) return null;

        return Clone(product, match.Barcode, match.QuantityPerScan);
    }

    public async Task<IReadOnlyList<ProductLookup>> SearchAsync(int companyId, int warehouseId,
        string query, int limit = 40, CancellationToken ct = default)
    {
        var key = SearchKeys.Normalize(query);
        if (key.Length == 0) return Array.Empty<ProductLookup>();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var results = new List<int>();

        // A typed number is almost always an Internal Search Number, so that product leads the
        // list — but the name search still runs underneath, because "50" could equally be
        // someone starting to type "50g".
        var trimmed = query.Trim();
        if (trimmed.Length <= 6 && int.TryParse(trimmed, out var number) && number > 0)
        {
            var byNumber = await db.Products
                .AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.IsActive && p.InternalNumber == number)
                .Select(p => p.Id)
                .FirstOrDefaultAsync(ct);

            if (byNumber != 0) results.Add(byNumber);
        }

        // Prefix hits use the (CompanyId, SearchKey) index and are what the cashier means almost
        // every time, so they are fetched first and only topped up with slower contains-matches.
        results.AddRange(await db.Products
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.IsActive && p.SearchKey.StartsWith(key)
                        && !results.Contains(p.Id))
            .OrderBy(p => p.SearchKey)
            .Take(limit)
            .Select(p => p.Id)
            .ToListAsync(ct));

        if (results.Count < limit)
        {
            // Widen to anything containing the text, and to the brand and shop alias — "balaji"
            // should find the whole brand, and a shop's own short name for an item should work
            // as well as the printed one.
            var more = await db.Products
                .AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.IsActive
                            && !results.Contains(p.Id)
                            && (p.SearchKey.Contains(key)
                                || (p.ShortName != null && p.ShortName.ToUpper().Contains(key))
                                || (p.Brand != null && p.Brand.Name.ToUpper().Contains(key))))
                .OrderBy(p => p.SearchKey)
                .Take(limit - results.Count)
                .Select(p => p.Id)
                .ToListAsync(ct);
            results.AddRange(more);
        }

        if (results.Count == 0) return Array.Empty<ProductLookup>();

        var rows = await Project(db, companyId, warehouseId)
            .Where(p => results.Contains(p.Id))
            .ToListAsync(ct);

        // Preserve the prefix-before-contains ordering the ID query established.
        var order = results.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        return rows.OrderBy(r => order[r.Id]).ToList();
    }

    public async Task<ProductLookup?> GetByIdAsync(int companyId, int warehouseId, int productId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await Project(db, companyId, warehouseId)
            .FirstOrDefaultAsync(p => p.Id == productId, ct);
    }

    public async Task<IReadOnlyList<ProductLookup>> BrowseAsync(int companyId, int warehouseId,
        bool noBarcodeOnly, int? categoryId, IReadOnlyCollection<int>? restrictToIds,
        int limit = 300, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var products = db.Products
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.IsActive);

        if (noBarcodeOnly) products = products.Where(p => !p.Barcodes.Any());
        if (categoryId is int cid) products = products.Where(p => p.CategoryId == cid);
        if (restrictToIds is not null) products = products.Where(p => restrictToIds.Contains(p.Id));

        return await ProjectFrom(products, db, warehouseId)
            .OrderBy(p => p.Name)
            .Take(limit)
            .ToListAsync(ct);
    }

    private static IQueryable<ProductLookup> Project(AppDbContext db, int companyId, int warehouseId) =>
        ProjectFrom(
            db.Products.AsNoTracking().Where(p => p.CompanyId == companyId && p.IsActive),
            db, warehouseId);

    private static IQueryable<ProductLookup> ProjectFrom(
        IQueryable<Product> products, AppDbContext db, int warehouseId)
    {
        // Only the filename is stored in the row; resolved here to a real path so every caller —
        // the billing tile included — can hand it straight to an Image control. Plain string
        // concatenation rather than Path.Combine because the SQLite provider can translate `+`
        // into SQL but not an arbitrary static method call.
        var imageDir = DbPaths.ProductImagesDirectory;

        return products
            .Select(p => new ProductLookup
            {
                Id = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                NameTamil = p.NameTamil,
                NameHindi = p.NameHindi,
                Barcode = p.Barcodes.Where(b => b.IsPrimary).Select(b => b.Barcode).FirstOrDefault(),
                InternalNumber = p.InternalNumber,
                BrandName = p.Brand!.Name,
                CategoryName = p.Category!.Name,
                HsnCode = p.HsnCode,
                GstRate = p.GstRate,
                CessRate = p.CessRate,
                UomCode = p.Uom!.Code,
                UomPrecision = p.Uom.QuantityPrecision,
                IsWeighed = p.IsWeighed,
                PurchasePrice = p.PurchasePrice,
                Mrp = p.Mrp,
                RetailPrice = p.RetailPrice,
                WholesalePrice = p.WholesalePrice,
                FeriwalaPrice = p.FeriwalaPrice,
                IsPriceInclusiveOfTax = p.IsPriceInclusiveOfTax,
                StockOnHand = db.StockLevels
                    .Where(s => s.ProductId == p.Id && s.WarehouseId == warehouseId)
                    .Sum(s => (decimal?)s.Quantity) ?? 0m,
                QuantityPerScan = 1m,
                ImagePath = p.ImagePath == null ? null : imageDir + "\\" + p.ImagePath,
            });
    }

    private static ProductLookup Clone(ProductLookup src, string barcode, decimal qtyPerScan) => new()
    {
        Id = src.Id,
        Sku = src.Sku,
        Name = src.Name,
        Barcode = barcode,
        BrandName = src.BrandName,
        CategoryName = src.CategoryName,
        HsnCode = src.HsnCode,
        GstRate = src.GstRate,
        CessRate = src.CessRate,
        UomCode = src.UomCode,
        UomPrecision = src.UomPrecision,
        IsWeighed = src.IsWeighed,
        PurchasePrice = src.PurchasePrice,
        Mrp = src.Mrp,
        RetailPrice = src.RetailPrice,
        WholesalePrice = src.WholesalePrice,
        FeriwalaPrice = src.FeriwalaPrice,
        IsPriceInclusiveOfTax = src.IsPriceInclusiveOfTax,
        StockOnHand = src.StockOnHand,
        QuantityPerScan = qtyPerScan <= 0m ? 1m : qtyPerScan,
        ImagePath = src.ImagePath,
    };
}
