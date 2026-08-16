// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings.
using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// The three stored prices, the automatic selection that picks between them, and the promise
/// that a customer's type never escapes onto anything they are handed.
/// </summary>
public class PricingAndCsvTests : IAsyncLifetime
{
    private string _dbFile = "";
    private string _csvDir = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-price-{Guid.NewGuid():N}.db");
        _csvDir = Path.Combine(Path.GetTempPath(), $"fmcgerp-csv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_csvDir);

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalNumberService, InternalNumberService>();
        services.AddSingleton<IProductService, ProductService>();
        services.AddSingleton<IProductCsvService, ProductCsvService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

        await using var db = await Factory.CreateDbContextAsync();
        _session = new SessionService();
        _session.SignIn(
            await db.Users.FirstAsync(),
            await db.Companies.FirstAsync(),
            await db.Warehouses.FirstAsync());
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
        try { Directory.Delete(_csvDir, true); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private BillingViewModel CreateViewModel() => new(
        _services.GetRequiredService<IProductLookupService>(),
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _session,
        new FakeAppSettings(),
        new HeldBillService(Factory),
        Factory);

    /// <summary>Lays 50g priced 17 wholesale / 18 retail / 16 feriwala, as in the brief.</summary>
    private async Task<ProductLookup> LaysAsync()
    {
        var products = _services.GetRequiredService<IProductService>();
        var created = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Lays 50g",
            Barcode = "890123456001",
            WholesalePrice = 17m,
            RetailPrice = 18m,
            FeriwalaPrice = 16m,
        });

        return (await _services.GetRequiredService<IProductLookupService>()
            .GetByIdAsync(_session.CompanyId, _session.WarehouseId, created.Id))!;
    }

    // ───────────────────────── three prices ─────────────────────────

    [Fact]
    public async Task TheThreePricesAreStoredSeparately()
    {
        var lays = await LaysAsync();

        Assert.Equal(17m, lays.WholesalePrice);
        Assert.Equal(18m, lays.RetailPrice);
        Assert.Equal(16m, lays.FeriwalaPrice);
    }

    [Theory]
    [InlineData(PriceTier.Wholesale, 17)]
    [InlineData(PriceTier.Retail, 18)]
    [InlineData(PriceTier.Feriwala, 16)]
    public async Task TheCustomerTypeChoosesThePrice(PriceTier tier, decimal expected)
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.ActiveTab!.PriceTier = tier;
        vm.AddProduct(lays, 1m);

        Assert.Equal(expected, vm.ActiveTab.Lines[0].UnitPrice);
    }

    [Fact]
    public async Task SelectingACustomerAdoptsTheirTypeAndRepricesTheBill()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 10m);

        // Walk-in starts at retail.
        Assert.Equal(PriceTier.Retail, vm.ActiveTab!.PriceTier);
        Assert.Equal(180m, vm.ActiveTab.Total);

        // Choosing a wholesale customer switches the whole bill onto wholesale.
        vm.ActiveTab.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        await vm.RepriceActiveTabAsync();

        Assert.Equal(PriceTier.Wholesale, vm.ActiveTab.PriceTier);
        Assert.Equal(17m, vm.ActiveTab.Lines[0].UnitPrice);
        Assert.Equal(170m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task AnEditedRateSticksToTheBillAndLeavesTheProductAlone()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.ActiveTab!.PriceTier = PriceTier.Wholesale;
        vm.AddProduct(lays, 10m);
        Assert.Equal(17m, vm.ActiveTab.Lines[0].UnitPrice);

        // Cashier knocks it to 16.50 for this bill only.
        vm.ActiveTab.Lines[0].UnitPrice = 16.5m;
        Assert.Equal(165m, vm.ActiveTab.Total);

        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 165m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var saved = await db.Products.FirstAsync(p => p.Id == lays.Id);

        // The stored wholesale price is untouched.
        Assert.Equal(17m, saved.WholesalePrice);
        Assert.Equal(18m, saved.RetailPrice);
        Assert.Equal(16m, saved.FeriwalaPrice);
    }

    // ───────────────────────── privacy ─────────────────────────

    [Fact]
    public async Task NoPrintedDocumentRevealsTheCustomerTypeOrTheOtherPrices()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.AddProduct(lays, 10m);

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);
        Assert.NotNull(invoice);

        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var saved = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == invoice!.Id);

        // The seeded shop is called "My FMCG Wholesale", and a shop is entitled to have the word
        // in its own trading name. Rename it here so the assertions below can only trip on a
        // genuine leak of the customer's price band.
        company.Name = "Abirami Biscuit Stall";

        foreach (var paper in new[] { ThermalPaper.Mm58, ThermalPaper.Mm80 })
        {
            var receipt = ThermalReceiptBuilder.Preview(company, saved, paper);

            // The customer's name is theirs to see; their price band is not.
            Assert.Contains("Shree Ganesh Kirana", receipt);

            foreach (var forbidden in new[]
                     {
                         "Wholesale", "Retail", "Feriwala",
                         "Type", "Price Level", "Category",
                     })
            {
                Assert.DoesNotContain(forbidden, receipt, StringComparison.OrdinalIgnoreCase);
            }

            // Only the rate actually charged appears â€” never the other two.
            Assert.Contains("17.00", receipt);
            Assert.DoesNotContain("18.00", receipt);
            Assert.DoesNotContain("16.00", receipt);
        }
    }

    [Fact]
    public async Task TheSavedInvoiceRecordsOnlyTheRateCharged()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.ActiveTab!.PriceTier = PriceTier.Feriwala;
        vm.AddProduct(lays, 5m);

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 80m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var line = await db.SalesInvoiceLines.SingleAsync(l => l.SalesInvoiceId == invoice!.Id);

        Assert.Equal(16m, line.UnitPrice);
        Assert.Equal(80m, line.LineTotal);
    }

    // ───────────────────────── csv ─────────────────────────

    /// <summary>Preview then apply, which is exactly what the import button does.</summary>
    private async Task<CsvImportResult> ImportAsync(IProductCsvService csv, string path)
    {
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        return await csv.ApplyAsync(_session.CompanyId, plans);
    }

    [Fact]
    public async Task ImportReadsTheThreePricesIntoTheirOwnFields()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "import.csv");

        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price\r\n" +
            "Lays 50g,890123456001,17,18,16\r\n" +
            "Parle-G,890123456002,9,10,8\r\n" +
            "Cadbury,890123456003,47,50,45\r\n");

        var result = await ImportAsync(csv, path);

        Assert.Equal(3, result.Imported);
        Assert.Empty(result.Errors);

        await using var db = await Factory.CreateDbContextAsync();
        var lays = await db.Products.FirstAsync(p => p.Name == "Lays 50g");

        Assert.Equal(17m, lays.WholesalePrice);
        Assert.Equal(18m, lays.RetailPrice);
        Assert.Equal(16m, lays.FeriwalaPrice);
    }

    [Fact]
    public async Task ImportUpdatesAProductAlreadyCarryingThatBarcode()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        await LaysAsync();

        var path = Path.Combine(_csvDir, "reprice.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price\r\n" +
            "Lays 50g,890123456001,19,21,18\r\n");

        var result = await ImportAsync(csv, path);

        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Updated);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Single(await db.Products.Where(p => p.Name == "Lays 50g").ToListAsync());

        var lays = await db.Products.FirstAsync(p => p.Name == "Lays 50g");
        Assert.Equal(19m, lays.WholesalePrice);
        Assert.Equal(21m, lays.RetailPrice);
        Assert.Equal(18m, lays.FeriwalaPrice);
    }

    [Fact]
    public async Task ABadRowIsSkippedAndTheRestStillImport()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "messy.csv");

        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price\r\n" +
            "Good One,890999000001,10,12,9\r\n" +
            ",890999000002,10,12,9\r\n" +           // no name
            "No Prices,890999000003,,,\r\n" +       // no prices
            "Another Good,890999000004,20,22,19\r\n");

        var plans = await csv.PreviewAsync(_session.CompanyId, path);

        // The preview classifies every row before anything is written.
        Assert.Equal(2, plans.Count(p => p.Action == CsvAction.New));
        Assert.Equal(1, plans.Count(p => p.Action == CsvAction.Error));  // no name
        Assert.Equal(1, plans.Count(p => p.Action == CsvAction.Skip));   // no prices

        var result = await csv.ApplyAsync(_session.CompanyId, plans);

        // One typo must not cost the whole price list.
        Assert.Equal(2, result.Imported);
    }

    [Fact]
    public async Task ImportToleratesRupeeSignsAndThousandsSeparators()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "formatted.csv");

        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price\r\n" +
            "Bulk Carton,890999111111,\"₹1,250\", ₹1300 ,1200.50\r\n");

        var result = await ImportAsync(csv, path);
        Assert.Equal(1, result.Imported);

        await using var db = await Factory.CreateDbContextAsync();
        var product = await db.Products.FirstAsync(p => p.Name == "Bulk Carton");

        Assert.Equal(1250m, product.WholesalePrice);
        Assert.Equal(1300m, product.RetailPrice);
        Assert.Equal(1200.50m, product.FeriwalaPrice);
    }

    [Fact]
    public async Task ExportWritesTheSpecifiedColumnsAndRoundTrips()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        await LaysAsync();

        var path = Path.Combine(_csvDir, "export.csv");
        await csv.ExportAsync(_session.CompanyId, path);

        var lines = await File.ReadAllLinesAsync(path);

        Assert.Equal(
            "Product Name,Manufacturer Barcode,All Barcodes,Internal Search Number," +
            "Wholesale Price,Retail Price,Feriwala Price,Status",
            lines[0]);

        var row = lines.First(l => l.StartsWith("Lays 50g,"));
        var cells = row.Split(',');

        Assert.Equal("Lays 50g", cells[0]);
        Assert.Equal("890123456001", cells[1]);
        Assert.Equal("890123456001", cells[2]);
        Assert.Equal("", cells[3]);              // barcoded, so no internal number
        Assert.Equal("17", cells[4]);
        Assert.Equal("18", cells[5]);
        Assert.Equal("16", cells[6]);
        Assert.Equal("Active", cells[7]);
    }

    [Fact]
    public async Task ExportCarriesTheInternalNumberAndEveryBarcode()
    {
        var products = _services.GetRequiredService<IProductService>();
        var csv = _services.GetRequiredService<IProductCsvService>();

        // No barcode, so it gets a number.
        var loose = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Loose Chivda", RetailPrice = 240m });
        Assert.NotNull(loose.InternalNumber);

        var lays = await LaysAsync();
        await products.AddBarcodeAsync(_session.CompanyId, lays.Id, "890123456002");

        var path = Path.Combine(_csvDir, "codes.csv");
        await csv.ExportAsync(_session.CompanyId, path);
        var lines = await File.ReadAllLinesAsync(path);

        var looseCells = lines.First(l => l.StartsWith("Loose Chivda,")).Split(',');
        Assert.Equal("", looseCells[1]);
        Assert.Equal(loose.InternalNumber.ToString(), looseCells[3]);

        // Every code the product answers to survives the round trip.
        var laysRow = lines.First(l => l.StartsWith("Lays 50g,"));
        Assert.Contains("890123456001 | 890123456002", laysRow);
    }

    [Fact]
    public async Task ImportAssignsTheLowestFreeNumberToUnbarcodedRows()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "numbers.csv");

        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\r\n" +
            "Lays 50g,890123456001,17,18,16,\r\n" +      // barcoded: no number
            "Local Mixture,,,25,20,1\r\n" +               // number chosen by hand
            "Special Sev,,,30,25,\r\n" +                  // number assigned
            "Local Farsan,,,28,24,\r\n");

        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        Assert.All(plans, p => Assert.Equal(CsvAction.New, p.Action));

        await csv.ApplyAsync(_session.CompanyId, plans);

        await using var db = await Factory.CreateDbContextAsync();

        Assert.Null((await db.Products.FirstAsync(p => p.Name == "Lays 50g")).InternalNumber);
        Assert.Equal(1, (await db.Products.FirstAsync(p => p.Name == "Local Mixture")).InternalNumber);

        // The two unnumbered rows take the next free numbers without colliding with the 1 above.
        var sev = (await db.Products.FirstAsync(p => p.Name == "Special Sev")).InternalNumber;
        var farsan = (await db.Products.FirstAsync(p => p.Name == "Local Farsan")).InternalNumber;

        Assert.NotEqual(sev, farsan);
        Assert.DoesNotContain(1, new[] { sev, farsan });
    }

    [Fact]
    public async Task ThePreviewFlagsANumberAlreadyTaken()
    {
        var products = _services.GetRequiredService<IProductService>();
        var csv = _services.GetRequiredService<IProductCsvService>();

        await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Existing Item", RetailPrice = 20m, InternalNumber = 7,
        });

        var path = Path.Combine(_csvDir, "clash.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\r\n" +
            "Different Item,,,30,25,7\r\n");

        var plan = Assert.Single(await csv.PreviewAsync(_session.CompanyId, path));

        Assert.Equal(CsvAction.Error, plan.Action);
        Assert.Contains("already assigned to Existing Item", plan.Message);
    }

    [Fact]
    public async Task ThePreviewChangesNothingUntilItIsApplied()
    {
        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "dryrun.csv");

        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price\r\n" +
            "Never Imported,890555000001,10,12,9\r\n");

        await csv.PreviewAsync(_session.CompanyId, path);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Never Imported"));
    }

    [Fact]
    public async Task ADisabledProductExportsAsDisabled()
    {
        var products = _services.GetRequiredService<IProductService>();
        var csv = _services.GetRequiredService<IProductCsvService>();

        var product = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Discontinued Item", RetailPrice = 15m });

        await products.UpdateAsync(product.Id,
            new NewProduct { Name = "Discontinued Item", RetailPrice = 15m }, isActive: false);

        var path = Path.Combine(_csvDir, "status.csv");
        await csv.ExportAsync(_session.CompanyId, path);

        var row = (await File.ReadAllLinesAsync(path))
            .First(l => l.StartsWith("Discontinued Item,"));

        Assert.EndsWith(",Disabled", row);
    }

    [Fact]
    public async Task EditingAProductKeepsItsBarcodes()
    {
        var products = _services.GetRequiredService<IProductService>();
        var lays = await LaysAsync();

        await products.AddBarcodeAsync(_session.CompanyId, lays.Id, "890123456002");

        await products.UpdateAsync(lays.Id, new NewProduct
        {
            Name = "Lays 50g Cream & Onion",
            WholesalePrice = 19m,
            RetailPrice = 20m,
            FeriwalaPrice = 18m,
        }, isActive: true);

        var codes = await products.GetBarcodesAsync(lays.Id);
        Assert.Equal(2, codes.Count);

        await using var db = await Factory.CreateDbContextAsync();
        var saved = await db.Products.FirstAsync(p => p.Id == lays.Id);

        Assert.Equal("Lays 50g Cream & Onion", saved.Name);
        Assert.Equal(19m, saved.WholesalePrice);
        Assert.Equal(20m, saved.RetailPrice);
        Assert.Equal(18m, saved.FeriwalaPrice);
    }
}


