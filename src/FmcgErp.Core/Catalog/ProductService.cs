using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

/// <summary>What the counter has to type to create a product mid-bill. Everything else waits.</summary>
public sealed class NewProduct
{
    public string Name { get; set; } = "";
    public string? NameTamil { get; set; }
    public string? NameHindi { get; set; }
    public decimal RetailPrice { get; set; }

    // Left at zero these fall back to the retail price when billed, so a hurried entry is still
    // a usable product rather than one that bills at nothing.
    public decimal WholesalePrice { get; set; }
    public decimal FeriwalaPrice { get; set; }
    public decimal PurchasePrice { get; set; }

    /// <summary>Manufacturer barcode. Blank means the product is found by its internal number.</summary>
    public string? Barcode { get; set; }

    /// <summary>
    /// Internal Search Number for goods with no manufacturer barcode. Null asks for the lowest
    /// available number; ignored entirely when a barcode is supplied.
    /// </summary>
    public int? InternalNumber { get; set; }

    public int? CategoryId { get; set; }
    public int? BrandId { get; set; }
    public string? HsnCode { get; set; }
    public decimal GstRate { get; set; }

    /// <summary>Just the stored filename (e.g. "a1b2c3.jpg"), not a full path. Null clears it.</summary>
    public string? ImagePath { get; set; }

    /// <summary>True for loose goods priced per kilo.</summary>
    public bool IsWeighed { get; set; }

    public decimal OpeningStock { get; set; }
}

/// <summary>A barcode row shown in the product's barcode list.</summary>
public sealed record BarcodeRow(int Id, string Barcode, bool IsPrimary, decimal QuantityPerScan);

/// <summary>Raised when a barcode is already pointing at a different product.</summary>
public sealed class BarcodeInUseException : Exception
{
    public BarcodeInUseException(string barcode, string productName, int productId)
        : base($"This barcode is already assigned to {productName}.")
    {
        Barcode = barcode;
        ProductName = productName;
        ProductId = productId;
    }

    public string Barcode { get; }
    public string ProductName { get; }
    public int ProductId { get; }
}

public interface IProductService
{
    Task<Product> CreateAsync(int companyId, NewProduct input, CancellationToken ct = default);

    Task<Product?> GetAsync(int productId, CancellationToken ct = default);

    /// <summary>
    /// Products already in the catalogue whose name is close to the one being typed, so a near
    /// duplicate can be spotted before it is created. Never blocks: two genuinely different
    /// items can share most of a name.
    /// </summary>
    Task<IReadOnlyList<Product>> FindSimilarAsync(
        int companyId, string name, CancellationToken ct = default);

    /// <summary>Saves edits to an existing product. Never touches its barcodes.</summary>
    Task UpdateAsync(int productId, NewProduct input, bool isActive, CancellationToken ct = default);

    /// <summary>
    /// Deletes a product outright. Refuses once it appears on a bill, because removing it would
    /// tear a hole in old invoices and reports — disable it instead.
    /// </summary>
    Task DeleteAsync(int productId, CancellationToken ct = default);

    /// <summary>True when the product has never been billed and so can safely be deleted.</summary>
    Task<bool> CanDeleteAsync(int productId, CancellationToken ct = default);

    /// <summary>
    /// Pushes a rate negotiated on a bill onto the product as its new saved price. Deliberately
    /// a separate, explicit call — editing a bill never changes the catalogue by itself.
    /// </summary>
    Task UpdateDefaultPriceAsync(int productId, PriceTier tier, decimal price,
        CancellationToken ct = default);

    Task<IReadOnlyList<BarcodeRow>> GetBarcodesAsync(int productId, CancellationToken ct = default);

    /// <summary>Links another barcode to a product. Throws <see cref="BarcodeInUseException"/>
    /// when the code already belongs to a different product.</summary>
    Task<BarcodeRow> AddBarcodeAsync(int companyId, int productId, string barcode,
        CancellationToken ct = default);

    Task UpdateBarcodeAsync(int companyId, int barcodeId, string barcode,
        CancellationToken ct = default);

    Task RemoveBarcodeAsync(int barcodeId, CancellationToken ct = default);

    /// <summary>
    /// The product already holding a barcode, or null if it is free. Used to check a whole batch
    /// of barcodes before a new product is created, so a clash on the third one never leaves the
    /// first two already saved.
    /// </summary>
    Task<(int ProductId, string ProductName)?> FindBarcodeOwnerAsync(
        int companyId, string barcode, CancellationToken ct = default);
}

public class ProductService : IProductService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IInternalNumberService _internalNumbers;

    public ProductService(
        IDbContextFactory<AppDbContext> dbFactory, IInternalNumberService internalNumbers)
    {
        _dbFactory = dbFactory;
        _internalNumbers = internalNumbers;
    }

    /// <summary>
    /// Creates a product from the minimum the counter can supply.
    ///
    /// A barcode identifies the product on its own. Without one the product gets an Internal
    /// Search Number instead — never both, since a second identifier would only be one more
    /// thing to keep unique.
    /// </summary>
    public async Task<Product> CreateAsync(int companyId, NewProduct input,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new InvalidOperationException("A product needs a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var barcode = input.Barcode?.Trim();
        var hasBarcode = !string.IsNullOrWhiteSpace(barcode);

        if (hasBarcode) await GuardBarcodeIsFreeAsync(db, barcode!, 0, null, ct);

        int? internalNumber = null;
        if (!hasBarcode)
        {
            internalNumber = input.InternalNumber
                             ?? await _internalNumbers.NextAvailableAsync(db, companyId, ct);

            await _internalNumbers.GuardIsFreeAsync(
                db, companyId, internalNumber.Value, null, ct);
        }

        var uomCode = input.IsWeighed ? "KG" : "PCS";
        var uom = await db.Uoms.FirstOrDefaultAsync(u => u.Code == uomCode, ct)
                  ?? await db.Uoms.FirstAsync(ct);

        var product = new Product
        {
            CompanyId = companyId,
            Sku = await NextSkuAsync(
                db, companyId, hasBarcode ? barcode! : $"ITEM-{internalNumber}", ct),
            InternalNumber = internalNumber,
            Name = input.Name.Trim(),
            NameTamil = string.IsNullOrWhiteSpace(input.NameTamil) ? null : input.NameTamil.Trim(),
            NameHindi = string.IsNullOrWhiteSpace(input.NameHindi) ? null : input.NameHindi.Trim(),
            SearchKey = SearchKeys.Normalize(input.Name),
            BrandId = input.BrandId,
            CategoryId = input.CategoryId,
            HsnCode = input.HsnCode,
            GstRate = input.GstRate,
            UomId = uom.Id,
            IsWeighed = input.IsWeighed,
            PurchasePrice = input.PurchasePrice,
            Mrp = input.RetailPrice,
            RetailPrice = input.RetailPrice,
            WholesalePrice = input.WholesalePrice,
            FeriwalaPrice = input.FeriwalaPrice,
            IsPriceInclusiveOfTax = true,
            ImagePath = input.ImagePath,
        };

        if (hasBarcode)
            product.Barcodes.Add(new ProductBarcode { Barcode = barcode!, IsPrimary = true });

        db.Products.Add(product);
        await db.SaveChangesAsync(ct);

        if (input.OpeningStock > 0m)
        {
            var warehouse = await db.Warehouses
                .Where(w => w.CompanyId == companyId && w.IsActive)
                .OrderByDescending(w => w.IsDefault)
                .FirstOrDefaultAsync(ct);

            if (warehouse is not null)
            {
                db.StockLevels.Add(new StockLevel
                {
                    CompanyId = companyId,
                    ProductId = product.Id,
                    WarehouseId = warehouse.Id,
                    Quantity = input.OpeningStock,
                });
                await db.SaveChangesAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        return product;
    }

    public async Task<Product?> GetAsync(int productId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == productId, ct);
    }

    public async Task UpdateAsync(
        int productId, NewProduct input, bool isActive, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new InvalidOperationException("A product needs a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct)
                      ?? throw new InvalidOperationException("That product no longer exists.");

        product.Name = input.Name.Trim();
        product.NameTamil = string.IsNullOrWhiteSpace(input.NameTamil) ? null : input.NameTamil.Trim();
        product.NameHindi = string.IsNullOrWhiteSpace(input.NameHindi) ? null : input.NameHindi.Trim();
        product.SearchKey = SearchKeys.Normalize(input.Name);
        product.CategoryId = input.CategoryId;
        product.BrandId = input.BrandId;
        product.HsnCode = input.HsnCode;
        product.GstRate = input.GstRate;
        product.PurchasePrice = input.PurchasePrice;
        product.ImagePath = input.ImagePath;

        // The three tier prices are stored separately and are never derived from one another.
        product.RetailPrice = input.RetailPrice;
        product.WholesalePrice = input.WholesalePrice;
        product.FeriwalaPrice = input.FeriwalaPrice;
        if (product.Mrp < input.RetailPrice) product.Mrp = input.RetailPrice;

        // Renumbering frees the old number for reuse, which is the point of filling gaps.
        if (input.InternalNumber != product.InternalNumber)
        {
            if (input.InternalNumber is int wanted)
            {
                await _internalNumbers.GuardIsFreeAsync(db, product.CompanyId, wanted, productId, ct);
                product.InternalNumber = wanted;
            }
            else
            {
                product.InternalNumber = null;
            }
        }

        product.IsActive = isActive;
        product.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> CanDeleteAsync(int productId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return !await db.SalesInvoiceLines.AnyAsync(l => l.ProductId == productId, ct);
    }

    public async Task DeleteAsync(int productId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return;

        if (await db.SalesInvoiceLines.AnyAsync(l => l.ProductId == productId, ct))
        {
            throw new InvalidOperationException(
                $"'{product.Name}' appears on past bills, so it cannot be deleted. " +
                "Disable it instead — it will stop showing in search but stay on old bills.");
        }

        // Barcodes cascade; stock rows and ledger entries have to go first.
        db.StockLevels.RemoveRange(db.StockLevels.Where(s => s.ProductId == productId));
        db.StockLedgers.RemoveRange(db.StockLedgers.Where(l => l.ProductId == productId));
        await db.SaveChangesAsync(ct);

        db.Products.Remove(product);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateDefaultPriceAsync(
        int productId, PriceTier tier, decimal price, CancellationToken ct = default)
    {
        if (price <= 0m)
            throw new InvalidOperationException("A price must be greater than zero.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct)
                      ?? throw new InvalidOperationException("That product no longer exists.");

        // Only the tier that was actually billed moves; the other two are left alone.
        switch (tier)
        {
            case PriceTier.Wholesale:
                product.WholesalePrice = price;
                break;
            case PriceTier.Feriwala:
                product.FeriwalaPrice = price;
                break;
            default:
                product.RetailPrice = price;
                if (product.Mrp < price) product.Mrp = price;
                break;
        }

        product.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Product>> FindSimilarAsync(
        int companyId, string name, CancellationToken ct = default)
    {
        var key = SearchKeys.Normalize(name);
        if (key.Length < 3) return Array.Empty<Product>();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // Either name contains the other: "Lays 50g" should flag against "Lays 50g Masala",
        // and typing the longer name should flag against the shorter one already on file.
        return await db.Products
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId
                        && (p.SearchKey == key
                            || p.SearchKey.Contains(key)
                            || key.Contains(p.SearchKey)))
            .OrderBy(p => p.Name)
            .Take(5)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<BarcodeRow>> GetBarcodesAsync(
        int productId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.ProductBarcodes
            .AsNoTracking()
            .Where(b => b.ProductId == productId)
            .OrderByDescending(b => b.IsPrimary)
            .ThenBy(b => b.Barcode)
            .Select(b => new BarcodeRow(b.Id, b.Barcode, b.IsPrimary, b.QuantityPerScan))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Adds another barcode to an existing product. Wholesale stock arrives with different codes
    /// on the pouch, the box and the case, and every one of them must ring up the same item
    /// rather than tempt someone into creating a duplicate product.
    /// </summary>
    public async Task<BarcodeRow> AddBarcodeAsync(int companyId, int productId, string barcode,
        CancellationToken ct = default)
    {
        barcode = (barcode ?? "").Trim();
        if (barcode.Length == 0)
            throw new InvalidOperationException("Enter or scan a barcode.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await GuardBarcodeIsFreeAsync(db, barcode, productId, excludeBarcodeId: null, ct);

        var isFirst = !await db.ProductBarcodes.AnyAsync(b => b.ProductId == productId, ct);

        var row = new ProductBarcode
        {
            ProductId = productId,
            Barcode = barcode,
            IsPrimary = isFirst,
            QuantityPerScan = 1m,
        };

        db.ProductBarcodes.Add(row);
        await db.SaveChangesAsync(ct);

        return new BarcodeRow(row.Id, row.Barcode, row.IsPrimary, row.QuantityPerScan);
    }

    public async Task UpdateBarcodeAsync(int companyId, int barcodeId, string barcode,
        CancellationToken ct = default)
    {
        barcode = (barcode ?? "").Trim();
        if (barcode.Length == 0)
            throw new InvalidOperationException("Enter or scan a barcode.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var row = await db.ProductBarcodes.FirstOrDefaultAsync(b => b.Id == barcodeId, ct)
                  ?? throw new InvalidOperationException("That barcode no longer exists.");

        await GuardBarcodeIsFreeAsync(db, barcode, row.ProductId, barcodeId, ct);

        row.Barcode = barcode;
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveBarcodeAsync(int barcodeId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var row = await db.ProductBarcodes.FirstOrDefaultAsync(b => b.Id == barcodeId, ct);
        if (row is null) return;

        var wasPrimary = row.IsPrimary;
        var productId = row.ProductId;

        db.ProductBarcodes.Remove(row);
        await db.SaveChangesAsync(ct);

        // A product should not be left with barcodes but no primary one, or the product list
        // would show a blank code for an item that scans perfectly well.
        if (wasPrimary)
        {
            var next = await db.ProductBarcodes
                .Where(b => b.ProductId == productId)
                .OrderBy(b => b.Id)
                .FirstOrDefaultAsync(ct);

            if (next is not null)
            {
                next.IsPrimary = true;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    public async Task<(int ProductId, string ProductName)?> FindBarcodeOwnerAsync(
        int companyId, string barcode, CancellationToken ct = default)
    {
        barcode = (barcode ?? "").Trim();
        if (barcode.Length == 0) return null;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var clash = await db.ProductBarcodes
            .Where(b => b.Barcode == barcode && b.Product!.CompanyId == companyId)
            .Select(b => new { b.ProductId, ProductName = b.Product!.Name })
            .FirstOrDefaultAsync(ct);

        return clash is null ? null : (clash.ProductId, clash.ProductName);
    }

    /// <summary>
    /// A barcode may belong to exactly one product. The unique index would catch a clash anyway,
    /// but it would surface as an opaque database error rather than naming the culprit.
    /// </summary>
    private static async Task GuardBarcodeIsFreeAsync(
        AppDbContext db, string barcode, int productId, int? excludeBarcodeId, CancellationToken ct)
    {
        var clash = await db.ProductBarcodes
            .Where(b => b.Barcode == barcode && b.Id != (excludeBarcodeId ?? 0))
            .Select(b => new { b.ProductId, ProductName = b.Product!.Name })
            .FirstOrDefaultAsync(ct);

        if (clash is null) return;

        throw new BarcodeInUseException(
            barcode,
            clash.ProductId == productId ? "this product" : clash.ProductName,
            clash.ProductId);
    }

    /// <summary>The SKU mirrors the barcode unless that is taken, which keeps it human-readable.</summary>
    private static async Task<string> NextSkuAsync(
        AppDbContext db, int companyId, string barcode, CancellationToken ct)
    {
        var candidate = barcode;
        var suffix = 1;

        while (await db.Products.AnyAsync(p => p.CompanyId == companyId && p.Sku == candidate, ct))
            candidate = $"{barcode}-{suffix++}";

        return candidate;
    }
}
