using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Security;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Setup;

public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken ct = default);
}

/// <summary>
/// Applies pending migrations on startup and, on a brand-new database, lays down the master data
/// the app cannot function without plus a small demo catalogue.
/// </summary>
public class DatabaseInitializer : IDatabaseInitializer
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IStockService _stock;

    public DatabaseInitializer(IDbContextFactory<AppDbContext> dbFactory, IStockService stock)
    {
        _dbFactory = dbFactory;
        _stock = stock;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await db.Database.MigrateAsync(ct);

        // WAL lets the billing counter keep writing while a report reads, which matters as soon
        // as a second machine on the LAN opens the same file.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);

        if (await db.Companies.AnyAsync(ct)) return;

        await SeedAsync(db, ct);
    }

    private async Task SeedAsync(AppDbContext db, CancellationToken ct)
    {
        var uoms = new[]
        {
            new Uom { Code = "PCS", Name = "Pieces", Type = UomType.Unit, ConversionToBase = 1m, QuantityPrecision = 0 },
            new Uom { Code = "PKT", Name = "Packet", Type = UomType.Unit, ConversionToBase = 1m, QuantityPrecision = 0 },
            new Uom { Code = "BOX", Name = "Box", Type = UomType.Unit, ConversionToBase = 1m, QuantityPrecision = 0 },
            new Uom { Code = "CTN", Name = "Carton", Type = UomType.Unit, ConversionToBase = 1m, QuantityPrecision = 0 },
            new Uom { Code = "KG", Name = "Kilogram", Type = UomType.Weight, ConversionToBase = 1m, QuantityPrecision = 3 },
            new Uom { Code = "GM", Name = "Gram", Type = UomType.Weight, ConversionToBase = 0.001m, QuantityPrecision = 0 },
            new Uom { Code = "LTR", Name = "Litre", Type = UomType.Weight, ConversionToBase = 1m, QuantityPrecision = 3 },
        };
        db.Uoms.AddRange(uoms);

        var company = new Company
        {
            Name = "My FMCG Wholesale",
            LegalName = "My FMCG Wholesale",
            City = "Mumbai",
            StateCode = "27",
            StateName = "Maharashtra",
            // Off by default: bills are plain totals with no tax. Switch on once the business is
            // GST registered — the per-product rates below are already in place for that day.
            IsGstEnabled = false,
            InvoiceFooterNote = "Goods once sold will not be taken back. Subject to local jurisdiction.",
        };
        db.Companies.Add(company);
        await db.SaveChangesAsync(ct);

        var warehouse = new Warehouse
        {
            CompanyId = company.Id,
            Name = "Main Store",
            Location = "Shop Floor",
            IsDefault = true,
        };
        db.Warehouses.Add(warehouse);

        var (ownerHash, ownerSalt) = PasswordHasher.Hash("admin");
        var (pinHash, pinSalt) = PasswordHasher.Hash("1234");
        db.Users.Add(new User
        {
            CompanyId = company.Id,
            Username = "admin",
            FullName = "Owner",
            PasswordHash = ownerHash,
            PasswordSalt = ownerSalt,
            PinHash = pinHash,
            PinSalt = pinSalt,
            Role = UserRole.Owner,
        });

        var categoryNames = new[]
        {
            "Chips", "Biscuits", "Chocolates", "Wafers", "Grocery",
            "Cold Drinks", "Namkeen", "Farsan", "Household", "Others",
        };
        var categories = categoryNames
            .Select(n => new Category { CompanyId = company.Id, Name = n })
            .ToDictionary(c => c.Name);
        db.Categories.AddRange(categories.Values);

        var brandNames = new[]
        {
            "Balaji", "Lays", "Kurkure", "Bingo", "Doritos", "Parle",
            "Britannia", "Cadbury", "Nestle", "Haldiram", "Local", "Sobisco",
        };
        var brands = brandNames
            .Select(n => new Brand { CompanyId = company.Id, Name = n })
            .ToDictionary(x => x.Name);
        db.Brands.AddRange(brands.Values);

        await db.SaveChangesAsync(ct);

        var uomByCode = uoms.ToDictionary(u => u.Code);
        var seedProducts = BuildDemoCatalogue();
        var products = new List<Product>();

        foreach (var s in seedProducts)
        {
            var product = new Product
            {
                CompanyId = company.Id,
                Sku = s.Sku,
                Name = s.Name,
                SearchKey = SearchKeys.Normalize(s.Name),
                BrandId = brands[s.Brand].Id,
                CategoryId = categories[s.Category].Id,
                HsnCode = s.Hsn,
                GstRate = s.GstRate,
                UomId = uomByCode[s.Uom].Id,
                IsWeighed = uomByCode[s.Uom].Type == UomType.Weight,
                PurchasePrice = s.Purchase,
                Mrp = s.Mrp,
                RetailPrice = s.Mrp,
                WholesalePrice = s.Wholesale,
                FeriwalaPrice = s.Feriwala,
                IsPriceInclusiveOfTax = true,
                ReorderLevel = 10m,
            };
            product.Barcodes.Add(new ProductBarcode { Barcode = s.Barcode, IsPrimary = true });
            products.Add(product);
        }

        db.Products.AddRange(products);
        await db.SaveChangesAsync(ct);

        foreach (var product in products)
        {
            await _stock.ApplyMovementAsync(db, new StockMovement
            {
                CompanyId = company.Id,
                ProductId = product.Id,
                WarehouseId = warehouse.Id,
                Type = StockMovementType.OpeningStock,
                QuantityChange = product.IsWeighed ? 25m : 100m,
                UnitCost = product.PurchasePrice,
                Notes = "Demo opening stock",
            }, ct);
        }

        db.Parties.AddRange(
            new Party
            {
                CompanyId = company.Id, Type = PartyType.Customer, Name = "Shree Ganesh Kirana",
                Mobile = "9820011223", City = "Mumbai", StateCode = "27",
                PriceTier = PriceTier.Wholesale, CreditLimit = 50000m,
            },
            new Party
            {
                CompanyId = company.Id, Type = PartyType.Feriwala, Name = "Ramesh (Route A)",
                Mobile = "9820044556", PriceTier = PriceTier.Feriwala, RouteName = "Route A",
            },
            new Party
            {
                CompanyId = company.Id, Type = PartyType.Supplier, Name = "Balaji Distributors",
                Mobile = "9820077889", City = "Mumbai", StateCode = "27",
            });

        await db.SaveChangesAsync(ct);
    }

    private sealed record SeedProduct(
        string Sku, string Name, string Brand, string Category, string Uom, string Barcode,
        string Hsn, decimal GstRate, decimal Purchase, decimal Mrp, decimal Wholesale, decimal Feriwala);

    /// <summary>
    /// A small demo catalogue so the till is usable the moment the app opens.
    /// GST rates and HSN codes here are PLACEHOLDERS for demonstration only — confirm the current
    /// rate for every line with your CA before billing real customers, and correct them in
    /// Products before going live.
    /// </summary>
    private static SeedProduct[] BuildDemoCatalogue() =>
    [
        new("BAL-SIM-30", "Balaji Simply Salted Wafers 30g", "Balaji", "Wafers", "PKT", "8901234500011", "2106", 5m, 7.20m, 10m, 8.50m, 9m),
        new("BAL-MAS-30", "Balaji Masala Wafers 30g", "Balaji", "Wafers", "PKT", "8901234500028", "2106", 5m, 7.20m, 10m, 8.50m, 9m),
        new("BAL-CHA-45", "Balaji Chatpata Wafers 45g", "Balaji", "Wafers", "PKT", "8901234500035", "2106", 5m, 14.50m, 20m, 17m, 18m),
        new("BAL-RAT-40", "Balaji Ratlami Sev 40g", "Balaji", "Namkeen", "PKT", "8901234500042", "2106", 5m, 7m, 10m, 8.50m, 9m),
        new("LAY-AMC-52", "Lays American Style Cream Onion 52g", "Lays", "Chips", "PKT", "8901234500059", "2106", 5m, 14.20m, 20m, 17m, 18m),
        new("LAY-MMM-52", "Lays Magic Masala 52g", "Lays", "Chips", "PKT", "8901234500066", "2106", 5m, 14.20m, 20m, 17m, 18m),
        new("LAY-CLS-52", "Lays Classic Salted 52g", "Lays", "Chips", "PKT", "8901234500073", "2106", 5m, 14.20m, 20m, 17m, 18m),
        new("KUR-MMJ-38", "Kurkure Masala Munch 38g", "Kurkure", "Namkeen", "PKT", "8901234500080", "2106", 5m, 7.10m, 10m, 8.50m, 9m),
        new("KUR-GRN-38", "Kurkure Green Chutney 38g", "Kurkure", "Namkeen", "PKT", "8901234500097", "2106", 5m, 7.10m, 10m, 8.50m, 9m),
        new("BIN-MMS-33", "Bingo Mad Angles Masala 33g", "Bingo", "Chips", "PKT", "8901234500103", "2106", 5m, 7.10m, 10m, 8.50m, 9m),
        new("BIN-TED-40", "Bingo Tedhe Medhe 40g", "Bingo", "Namkeen", "PKT", "8901234500110", "2106", 5m, 7.10m, 10m, 8.50m, 9m),
        new("DOR-NCH-50", "Doritos Nacho Cheese 50g", "Doritos", "Chips", "PKT", "8901234500127", "2106", 5m, 21m, 30m, 26m, 27.50m),
        new("PAR-GLU-79", "Parle-G Gold 79g", "Parle", "Biscuits", "PKT", "8901234500134", "1905", 5m, 7.10m, 10m, 8.60m, 9m),
        new("PAR-MON-75", "Parle Monaco Classic 63g", "Parle", "Biscuits", "PKT", "8901234500141", "1905", 5m, 7.20m, 10m, 8.60m, 9m),
        new("PAR-HDS-60", "Parle Hide & Seek 33g", "Parle", "Biscuits", "PKT", "8901234500158", "1905", 5m, 7.10m, 10m, 8.60m, 9m),
        new("BRI-GDM-76", "Britannia Good Day Cashew 75g", "Britannia", "Biscuits", "PKT", "8901234500165", "1905", 5m, 14.20m, 20m, 17.50m, 18.50m),
        new("BRI-MAR-70", "Britannia Marie Gold 70g", "Britannia", "Biscuits", "PKT", "8901234500172", "1905", 5m, 7.10m, 10m, 8.60m, 9m),
        new("BRI-BOU-60", "Britannia Bourbon 60g", "Britannia", "Biscuits", "PKT", "8901234500189", "1905", 5m, 14.20m, 20m, 17.50m, 18.50m),
        new("CAD-DMK-13", "Cadbury Dairy Milk 13.2g", "Cadbury", "Chocolates", "PCS", "8901234500196", "1806", 18m, 7.20m, 10m, 8.70m, 9m),
        new("CAD-DMK-50", "Cadbury Dairy Milk Silk 60g", "Cadbury", "Chocolates", "PCS", "8901234500202", "1806", 18m, 60m, 85m, 74m, 78m),
        new("CAD-5ST-25", "Cadbury 5 Star 25g", "Cadbury", "Chocolates", "PCS", "8901234500219", "1806", 18m, 7.20m, 10m, 8.70m, 9m),
        new("NES-KIT-27", "Nestle KitKat 4 Finger 27.5g", "Nestle", "Chocolates", "PCS", "8901234500226", "1806", 18m, 14.30m, 20m, 17.50m, 18.50m),
        new("NES-MUN-18", "Nestle Munch 18g", "Nestle", "Chocolates", "PCS", "8901234500233", "1806", 18m, 7.20m, 10m, 8.70m, 9m),
        new("HAL-ALO-200", "Haldiram Aloo Bhujia 200g", "Haldiram", "Namkeen", "PKT", "8901234500240", "2106", 5m, 38m, 52m, 45m, 48m),
        new("HAL-MOO-200", "Haldiram Moong Dal 200g", "Haldiram", "Namkeen", "PKT", "8901234500257", "2106", 5m, 38m, 52m, 45m, 48m),
        new("FAR-SEV-KG", "Loose Sev Farsan", "Local", "Farsan", "KG", "8901234500264", "2106", 5m, 180m, 260m, 220m, 235m),
        new("FAR-CHI-KG", "Loose Chivda Farsan", "Local", "Farsan", "KG", "8901234500271", "2106", 5m, 170m, 250m, 210m, 225m),
        new("FAR-GAT-KG", "Loose Gathiya Farsan", "Local", "Farsan", "KG", "8901234500288", "2106", 5m, 175m, 255m, 215m, 230m),
        new("SOB-MAR-LGT", "Sobisco Marie Light Biscuit", "Sobisco", "Biscuits", "PKT", "8906001230011", "1905", 5m, 28m, 40m, 34m, 36m),
        new("SOB-SWT-200", "Sobisco Sweet & Salt 200g", "Sobisco", "Biscuits", "PKT", "8906001230028", "1905", 5m, 20m, 30m, 25m, 27m),
        new("SOB-RSK-200", "Sobisco Premium Elaichi Rusk 200g", "Sobisco", "Biscuits", "PKT", "8906001230035", "1905", 5m, 22m, 35m, 28m, 30m),
        new("SOB-GLU-100", "Sobisco Glucose Power 100g", "Sobisco", "Biscuits", "PKT", "8906001230042", "1905", 5m, 7m, 10m, 8.5m, 9m),
        new("SOB-CHK-120", "Sobisco Choco Delite Biscuits 120g", "Sobisco", "Biscuits", "PKT", "8906001230059", "1905", 5m, 18m, 25m, 21m, 23m),
        new("SOB-MAR-CTN", "Sobisco Marie Light Case (24 Pkt)", "Sobisco", "Biscuits", "CTN", "8906001230066", "1905", 5m, 650m, 960m, 810m, 850m),
    ];
}
