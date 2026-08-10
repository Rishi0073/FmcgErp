using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

/// <summary>What the counter has to type to create a product mid-bill. Everything else waits.</summary>
public sealed class NewProduct
{
    public string Name { get; set; } = "";
    public decimal RetailPrice { get; set; }

    // Left at zero these fall back to the retail price when billed, so a hurried entry is still
    // a usable product rather than one that bills at nothing.
    public decimal WholesalePrice { get; set; }
    public decimal FeriwalaPrice { get; set; }
    public decimal PurchasePrice { get; set; }

    /// <summary>Manufacturer barcode. Blank means one is generated.</summary>
    public string? Barcode { get; set; }

    public int? CategoryId { get; set; }
    public int? BrandId { get; set; }
    public string? HsnCode { get; set; }
    public decimal GstRate { get; set; }

    /// <summary>True for loose goods priced per kilo.</summary>
    public bool IsWeighed { get; set; }

    public decimal OpeningStock { get; set; }
}

public interface IProductService
{
    Task<Product> CreateAsync(int companyId, NewProduct input, CancellationToken ct = default);
}

public class ProductService : IProductService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IInternalCodeService _internalCodes;

    public ProductService(
        IDbContextFactory<AppDbContext> dbFactory, IInternalCodeService internalCodes)
    {
        _dbFactory = dbFactory;
        _internalCodes = internalCodes;
    }

    /// <summary>
    /// Creates a product from the minimum the counter can supply. A missing barcode is generated
    /// rather than refused, and stock is optional — neither should ever stop a sale.
    /// </summary>
    public async Task<Product> CreateAsync(int companyId, NewProduct input,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new InvalidOperationException("A product needs a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var barcode = input.Barcode?.Trim();
        if (string.IsNullOrWhiteSpace(barcode))
            barcode = await _internalCodes.NextAsync(db, companyId, ct);

        if (await db.ProductBarcodes.AnyAsync(b => b.Barcode == barcode, ct))
            throw new InvalidOperationException($"Barcode '{barcode}' is already in use.");

        var uomCode = input.IsWeighed ? "KG" : "PCS";
        var uom = await db.Uoms.FirstOrDefaultAsync(u => u.Code == uomCode, ct)
                  ?? await db.Uoms.FirstAsync(ct);

        var product = new Product
        {
            CompanyId = companyId,
            Sku = await NextSkuAsync(db, companyId, barcode, ct),
            Name = input.Name.Trim(),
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
        };

        product.Barcodes.Add(new ProductBarcode { Barcode = barcode, IsPrimary = true });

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
