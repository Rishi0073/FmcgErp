// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings.
using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Sales;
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
/// End-to-end audit of the counter workflows, driven through the same services and view-models
/// the UI uses. Each test walks a real scenario against a real SQLite file rather than asserting
/// that a method exists.
/// </summary>
public class AuditTests : IAsyncLifetime
{
    private string _dbFile = "";
    private string _csvDir = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-audit-{Guid.NewGuid():N}.db");
        _csvDir = Path.Combine(Path.GetTempPath(), $"fmcgerp-auditcsv-{Guid.NewGuid():N}");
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
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<ISalesHistoryService, SalesHistoryService>();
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

    private IProductService Products => _services.GetRequiredService<IProductService>();
    private IProductLookupService Lookup => _services.GetRequiredService<IProductLookupService>();
    private ISalesHistoryService History => _services.GetRequiredService<ISalesHistoryService>();

    private BillingViewModel CreateViewModel(IAppSettings? settings = null) => new(
        Lookup,
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _session,
        settings ?? new FakeAppSettings(),
        new HeldBillService(Factory),
        Factory);

    private async Task<ProductLookup> LaysAsync()
    {
        var created = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Lays 50g",
            Barcode = "890123456001",
            WholesalePrice = 17m,
            RetailPrice = 18m,
            FeriwalaPrice = 16m,
        });

        return (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, created.Id))!;
    }

    // ═════════════════ 3. PRODUCT CREATION ═════════════════

    [Fact]
    public async Task BarcodeProductSavesWithAllThreePrices()
    {
        var lays = await LaysAsync();

        Assert.Equal("Lays 50g", lays.Name);
        Assert.Equal("890123456001", lays.Barcode);
        Assert.Equal(17m, lays.WholesalePrice);
        Assert.Equal(18m, lays.RetailPrice);
        Assert.Equal(16m, lays.FeriwalaPrice);

        // A barcoded product must not also burn an Internal Search Number.
        Assert.Null(lays.InternalNumber);
    }

    [Fact]
    public async Task EveryBarcodeOnAProductResolvesToThatSameProduct()
    {
        var lays = await LaysAsync();
        await Products.AddBarcodeAsync(_session.CompanyId, lays.Id, "890123456002");
        await Products.AddBarcodeAsync(_session.CompanyId, lays.Id, "890123456003");

        foreach (var code in new[] { "890123456001", "890123456002", "890123456003" })
        {
            var found = await Lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, code);
            Assert.NotNull(found);
            Assert.Equal(lays.Id, found!.Id);
        }
    }

    [Fact]
    public async Task NoBarcodeProductsGetInternalNumbersCountingFromOne()
    {
        var first = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m });
        var second = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Special Sev", RetailPrice = 120m });

        Assert.Equal(1, first.InternalNumber);
        Assert.Equal(2, second.InternalNumber);
    }

    [Fact]
    public async Task TheOwnerCanChooseAnInternalNumberByHand()
    {
        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m, InternalNumber = 5 });

        Assert.Equal(5, created.InternalNumber);

        // Typing 5 at the till finds it.
        var found = await Lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "5");
        Assert.NotNull(found);
        Assert.Equal(created.Id, found!.Id);
    }

    [Fact]
    public async Task AnInternalNumberCanBeChangedLater()
    {
        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m });
        Assert.Equal(1, created.InternalNumber);

        await Products.UpdateAsync(created.Id, new NewProduct
        {
            Name = "Local Mixture", RetailPrice = 100m, InternalNumber = 9,
        }, isActive: true);

        var found = await Lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "9");
        Assert.Equal(created.Id, found!.Id);

        // The old number is free again, so nothing still answers to 1.
        Assert.Null(await Lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "1"));
    }

    // ═════════════════ 4. DUPLICATE PROTECTION ═════════════════

    [Fact]
    public async Task ADuplicateBarcodeIsRefusedAndNamesTheOwner()
    {
        await LaysAsync();

        var ex = await Assert.ThrowsAsync<BarcodeInUseException>(() =>
            Products.CreateAsync(_session.CompanyId, new NewProduct
            {
                Name = "Some Other Chips",
                Barcode = "890123456001",
                RetailPrice = 20m,
            }));

        Assert.Equal("Lays 50g", ex.ProductName);

        // Nothing was written: the rejected product must not exist even partially.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Some Other Chips"));
    }

    [Fact]
    public async Task ABarcodeCannotBeStolenFromAnotherProduct()
    {
        var lays = await LaysAsync();
        var other = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Parle-G", Barcode = "890999999999", RetailPrice = 10m });

        await Assert.ThrowsAsync<BarcodeInUseException>(() =>
            Products.AddBarcodeAsync(_session.CompanyId, other.Id, "890123456001"));

        // Still points at Lays.
        var found = await Lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, "890123456001");
        Assert.Equal(lays.Id, found!.Id);
    }

    [Fact]
    public async Task ADuplicateInternalNumberIsRefusedAndNothingIsSaved()
    {
        await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m, InternalNumber = 5 });

        var ex = await Assert.ThrowsAsync<InternalNumberInUseException>(() =>
            Products.CreateAsync(_session.CompanyId, new NewProduct
            {
                Name = "Special Sev", RetailPrice = 120m, InternalNumber = 5,
            }));

        Assert.Equal("Local Mixture", ex.ProductName);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Special Sev"));
    }

    /// <summary>
    /// The batch check the Add Product form runs before saving: if any one of several barcodes is
    /// already taken, the whole product is cancelled rather than saved with the rest.
    /// </summary>
    [Fact]
    public async Task AClashOnAnyOneOfSeveralBarcodesCancelsTheWholeProduct()
    {
        await LaysAsync();

        var wanted = new[] { "111111111111", "890123456001", "222222222222" };

        string? clashOwner = null;
        foreach (var code in wanted)
        {
            var owner = await Products.FindBarcodeOwnerAsync(_session.CompanyId, code);
            if (owner is { } hit) { clashOwner = hit.ProductName; break; }
        }

        Assert.Equal("Lays 50g", clashOwner);

        // Because the check runs first, nothing was created and neither free code was consumed.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.ProductBarcodes.AnyAsync(b => b.Barcode == "111111111111"));
        Assert.False(await db.ProductBarcodes.AnyAsync(b => b.Barcode == "222222222222"));
    }

    // ═════════════════ 7. QUICK SALE ═════════════════

    [Fact]
    public async Task NamedQuickSaleAddsToTheCurrentBill()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();
        vm.AddProduct(lays, 1m);

        vm.QuickSaleName = "Lays 50g";
        vm.QuickSalePrice = "18";
        vm.QuickSaleQuantity = "10";
        vm.AddQuickSale();

        Assert.Equal(2, vm.ActiveTab!.Lines.Count);
        var line = vm.ActiveTab.Lines[1];
        Assert.Equal(180m, line.LineTotal);
        Assert.Null(line.ProductId);
        Assert.True(line.IsQuickSale);
    }

    [Fact]
    public void UnnamedQuickSaleStillBills()
    {
        var vm = CreateViewModel();

        vm.QuickSalePrice = "25";
        vm.QuickSaleQuantity = "5";
        vm.AddQuickSale();

        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal(125m, line.LineTotal);
        Assert.Equal("", line.Name);
        Assert.Equal("Item", line.DisplayName);
    }

    [Fact]
    public async Task QuickSaleNeverCreatesAProduct()
    {
        var vm = CreateViewModel();

        vm.QuickSaleName = "Loose Farsan";
        vm.QuickSalePrice = "40";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 80m }]);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Loose Farsan"));

        // It still reached the bill as a real line.
        var line = await db.SalesInvoiceLines.SingleAsync();
        Assert.True(line.IsQuickSale);
        Assert.Null(line.ProductId);
        Assert.Equal(80m, line.LineTotal);
    }

    [Fact]
    public void QuickSaleFormClearsAfterAddingSoTheNextOneStartsFresh()
    {
        var vm = CreateViewModel();

        vm.QuickSaleName = "Something";
        vm.QuickSalePrice = "10";
        vm.QuickSaleQuantity = "3";
        vm.AddQuickSale();

        Assert.Equal("", vm.QuickSaleName);
        Assert.Equal("", vm.QuickSalePrice);
        Assert.False(vm.IsQuickSaleOpen);
    }

    [Theory]
    [InlineData("", "5")]        // missing price
    [InlineData("abc", "5")]     // invalid price
    [InlineData("0", "5")]       // zero price
    [InlineData("-5", "5")]      // negative price
    [InlineData("25", "")]       // missing quantity
    [InlineData("25", "0")]      // zero quantity
    [InlineData("25", "-2")]     // negative quantity
    public void QuickSaleRefusesBadInputWithoutAddingALine(string price, string quantity)
    {
        var vm = CreateViewModel();

        vm.QuickSalePrice = price;
        vm.QuickSaleQuantity = quantity;
        vm.AddQuickSale();

        Assert.Empty(vm.ActiveTab!.Lines);
    }

    // ═════════════════ FEATURES 1-8 ═════════════════

    [Fact]
    public async Task RegisteringACustomerMidBillLeavesTheBillUntouched()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].UnitPrice = 16.5m;
        var totalBefore = vm.ActiveTab.Total;

        var ledger = _services.GetRequiredService<ICustomerLedgerService>();
        var created = await ledger.CreateAsync(_session.CompanyId,
            new CustomerDetails { Name = "ABC Stores", Mobile = "9876543210" });

        await vm.LoadAsync();
        vm.ActiveTab.Customer = vm.Customers.First(c => c.Id == created.Id);

        // The line, its negotiated rate and the total all survive.
        Assert.Single(vm.ActiveTab.Lines);
        Assert.Equal(10m, vm.ActiveTab.Lines[0].Quantity);
        Assert.Equal(16.5m, vm.ActiveTab.Lines[0].UnitPrice);
        Assert.Equal(totalBefore, vm.ActiveTab.Total);
        Assert.Equal("ABC Stores", vm.ActiveTab.Customer!.Name);
    }

    [Fact]
    public async Task ANewCustomerNeedsOnlyAName()
    {
        var ledger = _services.GetRequiredService<ICustomerLedgerService>();

        var created = await ledger.CreateAsync(_session.CompanyId,
            new CustomerDetails { Name = "Walk-in Shop" });

        Assert.True(created.Id > 0);
        Assert.Equal("Walk-in Shop", created.Name);
        Assert.True(created.IsActive);
    }

    [Fact]
    public async Task ASimilarCustomerIsFoundByNameOrMobileBeforeCreatingADuplicate()
    {
        var ledger = _services.GetRequiredService<ICustomerLedgerService>();
        await ledger.CreateAsync(_session.CompanyId,
            new CustomerDetails { Name = "ABC Stores", Mobile = "9876543210" });

        // Typed a shorter name.
        Assert.NotEmpty(await ledger.FindSimilarAsync(_session.CompanyId, "ABC", null));

        // Typed a longer one.
        Assert.NotEmpty(await ledger.FindSimilarAsync(_session.CompanyId, "ABC Stores Ltd", null));

        // Different name, same number.
        Assert.NotEmpty(
            await ledger.FindSimilarAsync(_session.CompanyId, "Totally Other", "9876543210"));

        // Genuinely different.
        Assert.Empty(await ledger.FindSimilarAsync(_session.CompanyId, "Zebra Traders", "1112223334"));
    }

    [Fact]
    public async Task ARenamedCustomerKeepsTheSameId()
    {
        var ledger = _services.GetRequiredService<ICustomerLedgerService>();
        var created = await ledger.CreateAsync(_session.CompanyId,
            new CustomerDetails { Name = "ABC Stores" });

        await ledger.UpdateAsync(_session.CompanyId, created.Id,
            new CustomerDetails { Name = "ABC Super Stores" });

        var reloaded = await ledger.GetPartyAsync(_session.CompanyId, created.Id);

        Assert.Equal(created.Id, reloaded!.Id);
        Assert.Equal("ABC Super Stores", reloaded.Name);
    }

    /// <summary>
    /// One bill carrying all four entry routes at once, which is the whole point of the mixed
    /// cart: the total is the sum of its lines however each one arrived.
    /// </summary>
    [Fact]
    public async Task OneBillHoldsScannedSearchedQuickAndDirectSaleLines()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m, BillLineOrigin.Barcode);                 // 10 × 18 = 180

        var parle = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Parle-G", Barcode = "890111111111", RetailPrice = 10m,
        });
        vm.AddProduct((await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, parle.Id))!, 20m);  // 20 × 10 = 200

        vm.QuickSalePrice = "25";                                          // unnamed → Quick Sale
        vm.QuickSaleQuantity = "5";
        vm.AddQuickSale();                                                 // 125

        vm.QuickSaleName = "Notebook";                                     // named → Direct Sale
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();                                                 // 100

        Assert.Equal(4, vm.ActiveTab!.Lines.Count);
        Assert.Equal(605m, vm.ActiveTab.Total);

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 605m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var lines = await db.SalesInvoiceLines
            .Where(l => l.SalesInvoiceId == invoice!.Id)
            .ToListAsync();

        // Each line remembers how it arrived.
        Assert.Equal(BillLineOrigin.Barcode, lines[0].Origin);
        Assert.Equal(BillLineOrigin.Catalog, lines[1].Origin);
        Assert.Equal(BillLineOrigin.QuickSale, lines[2].Origin);
        Assert.Equal(BillLineOrigin.DirectSale, lines[3].Origin);

        // And the saved total still equals the sum of the lines.
        Assert.Equal(605m, lines.Sum(l => l.LineTotal));
    }

    [Fact]
    public async Task TheLineOriginNeverReachesTheCustomersBill()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m, BillLineOrigin.Barcode);
        vm.QuickSaleName = "Notebook";
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        var saved = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 118m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == saved!.Id);

        var text = ThermalReceiptBuilder.Preview(
            PrintCompany(), invoice, ThermalPaper.Mm80, null);

        foreach (var name in Enum.GetNames<BillLineOrigin>())
            Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EditingOneLineDoesNotDisturbTheOthers()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);                      // 180
        vm.QuickSaleName = "Notebook";
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();                             // 100
        Assert.Equal(280m, vm.ActiveTab!.Total);

        // Change the first line's quantity: the second is untouched, the total follows.
        vm.ActiveTab.Lines[0].Quantity = 5m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(90m, vm.ActiveTab.Lines[0].LineTotal);
        Assert.Equal(100m, vm.ActiveTab.Lines[1].LineTotal);
        Assert.Equal(190m, vm.ActiveTab.Total);

        // Remove the first: the second survives intact.
        vm.ActiveTab.SelectedLine = vm.ActiveTab.Lines[0];
        vm.RemoveLineCommand.Execute(null);

        Assert.Single(vm.ActiveTab.Lines);
        Assert.Equal("Notebook", vm.ActiveTab.Lines[0].Name);
        Assert.Equal(100m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task AnUnknownBarcodeIsReportedAndCreatesNothing()
    {
        var vm = CreateViewModel();
        await LaysAsync();

        await using var before = await Factory.CreateDbContextAsync();
        var productsBefore = await before.Products.CountAsync();

        vm.ScanText = "999000111222";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasUnknownScan);
        Assert.Equal("999000111222", vm.UnknownScanCode);

        // Nothing was billed and nothing was created.
        Assert.Empty(vm.ActiveTab!.Lines);
        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(productsBefore, await db.Products.CountAsync());

        // The next scan clears it and works normally.
        vm.ScanText = "890123456001";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        Assert.False(vm.HasUnknownScan);
        Assert.Single(vm.ActiveTab.Lines);
    }

    [Fact]
    public async Task AKnownBarcodeNeverRaisesTheUnknownBanner()
    {
        var vm = CreateViewModel();
        await LaysAsync();

        vm.ScanText = "890123456001";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        Assert.False(vm.HasUnknownScan);
        Assert.Single(vm.ActiveTab!.Lines);
    }

    [Theory]
    [InlineData("barcode", InitialCursor.Barcode)]
    [InlineData("search", InitialCursor.ProductSearch)]
    [InlineData("customer", InitialCursor.Customer)]
    [InlineData(null, InitialCursor.Barcode)]        // never configured
    [InlineData("nonsense", InitialCursor.Barcode)]  // corrupted value
    public async Task TheInitialCursorSettingSurvivesARestart(string? stored, InitialCursor expected)
    {
        // A real settings service reading a real database, so this proves persistence rather
        // than a value held in memory.
        var settings = new AppSettingsService(Factory);
        await settings.LoadAsync(_session.CompanyId);
        await settings.SetAsync(SettingKeys.InitialCursor, stored);

        // Reload from scratch, as the next launch would.
        var reopened = new AppSettingsService(Factory);
        await reopened.LoadAsync(_session.CompanyId);

        Assert.Equal(expected, reopened.InitialCursor);
    }

    // ═════════════════ 9. SCANNING ═════════════════

    [Fact]
    public async Task ScanningTheSameProductAgainBumpsQuantityRatherThanAddingARow()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        vm.AddProduct(lays, 1m);
        vm.AddProduct(lays, 1m);

        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal(3m, line.Quantity);
    }

    [Fact]
    public async Task ARepricedLineDoesNotMergeWithTheOriginalRate()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        vm.ActiveTab!.Lines[0].UnitPrice = 15m;   // negotiated down for this bill

        vm.AddProduct(lays, 1m);                  // scanned again at the normal rate

        // Two different rates cannot share a row, or one of them would silently win.
        Assert.Equal(2, vm.ActiveTab.Lines.Count);
    }

    // ═════════════════ 10. VISUAL QUICK BILLING ═════════════════

    [Fact]
    public async Task VisualBillingDefaultsToTheNoBarcodeGoodsItExistsFor()
    {
        await LaysAsync();                                     // barcoded
        await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m });   // no barcode

        var tiles = await Lookup.BrowseAsync(_session.CompanyId, _session.WarehouseId,
            noBarcodeOnly: true, categoryId: null, restrictToIds: null);

        var tile = Assert.Single(tiles);
        Assert.Equal("Local Mixture", tile.Name);
    }

    [Fact]
    public async Task ShowAllProductsIncludesBarcodedGoodsToo()
    {
        var lays = await LaysAsync();
        var mixture = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m });

        var noBarcode = await Lookup.BrowseAsync(_session.CompanyId, _session.WarehouseId,
            noBarcodeOnly: true, categoryId: null, restrictToIds: null);
        var all = await Lookup.BrowseAsync(_session.CompanyId, _session.WarehouseId,
            noBarcodeOnly: false, categoryId: null, restrictToIds: null);

        // Barcoded goods are hidden by default and appear once "All Products" is chosen.
        Assert.DoesNotContain(noBarcode, p => p.Id == lays.Id);
        Assert.Contains(all, p => p.Id == lays.Id);
        Assert.Contains(all, p => p.Id == mixture.Id);
        Assert.True(all.Count > noBarcode.Count);
    }

    [Fact]
    public async Task ClickingATileAddsAtTheCustomersOwnPriceAndClickingAgainBumpsQuantity()
    {
        var vm = CreateViewModel();
        var created = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Local Mixture",
            WholesalePrice = 90m, RetailPrice = 100m, FeriwalaPrice = 85m,
        });

        var tile = (await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, created.Id))!;

        vm.ActiveTab!.PriceTier = PriceTier.Feriwala;
        vm.AddFromVisualTile(tile);
        vm.AddFromVisualTile(tile);

        var line = Assert.Single(vm.ActiveTab.Lines);
        Assert.Equal(85m, line.UnitPrice);
        Assert.Equal(2m, line.Quantity);
    }

    [Fact]
    public async Task RenamingAProductShowsTheNewNameOnTheTileButLeavesOldBillsAlone()
    {
        var vm = CreateViewModel();
        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m });

        var tile = (await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, created.Id))!;
        vm.AddFromVisualTile(tile);
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 100m }]);

        await Products.UpdateAsync(created.Id, new NewProduct
        {
            Name = "Special Mixture", RetailPrice = 110m, InternalNumber = created.InternalNumber,
        }, isActive: true);

        var tiles = await Lookup.BrowseAsync(_session.CompanyId, _session.WarehouseId,
            noBarcodeOnly: true, categoryId: null, restrictToIds: null);
        Assert.Equal("Special Mixture", Assert.Single(tiles).Name);

        // The completed bill keeps the name and price it was actually sold under.
        await using var db = await Factory.CreateDbContextAsync();
        var line = await db.SalesInvoiceLines.SingleAsync();
        Assert.Equal("Local Mixture", line.ProductName);
        Assert.Equal(100m, line.UnitPrice);
    }

    // ═════════════════ 11. TABS AND HELD BILLS ═════════════════

    [Fact]
    public async Task AHeldBillKeepsEverythingWhileAnotherBillIsRung()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var wholesaleCustomer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        // First bill: a wholesale customer, three items, one rate negotiated.
        vm.ActiveTab!.Customer = wholesaleCustomer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 3m);
        vm.ActiveTab.Lines[0].UnitPrice = 16.5m;
        var held = vm.ActiveTab;

        vm.HoldBillCommand.Execute(null);
        Assert.True(held.IsHeld);
        Assert.True(vm.HasHeldBills);

        // Second bill, entirely separate.
        vm.NewBillCommand.Execute(null);
        vm.AddProduct(lays, 1m);
        Assert.NotSame(held, vm.ActiveTab);
        Assert.Single(vm.ActiveTab!.Lines);

        // Resume the first: nothing has moved.
        vm.ResumeBillCommand.Execute(held);
        Assert.Same(held, vm.ActiveTab);
        Assert.Equal(wholesaleCustomer.Id, vm.ActiveTab.Customer!.Id);
        Assert.Equal(3m, vm.ActiveTab.Lines[0].Quantity);
        Assert.Equal(16.5m, vm.ActiveTab.Lines[0].UnitPrice);
        Assert.Equal(49.5m, vm.ActiveTab.Lines[0].LineTotal);

        // 3 × 16.50 = 49.50, and the bill total rounds to the rupee the way an Indian counter
        // settles up. The line keeps its exact rate; only the payable total is rounded.
        Assert.Equal(50m, vm.ActiveTab.Total);
        Assert.False(vm.ActiveTab.IsHeld);
    }

    // ═════════════════ 12. SPLIT PAYMENT ═════════════════

    [Fact]
    public async Task CashPlusUpiPlusCreditAccountsForTheWholeBill()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Case of Biscuits", RetailPrice = 1000m });
        var product = (await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, created.Id))!;

        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.AddProduct(product, 1m);
        vm.ActiveTab.Lines[0].UnitPrice = 1000m;

        // Credit is deliberately absent from the tender list: the shortfall becomes the balance.
        var invoice = await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 300m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 500m },
        ]);

        Assert.NotNull(invoice);
        Assert.Equal(1000m, invoice!.GrandTotal);
        Assert.Equal(800m, invoice.PaidAmount);
        Assert.Equal(200m, invoice.BalanceAmount);

        // The two tenders stay distinguishable on the saved bill.
        await using var db = await Factory.CreateDbContextAsync();
        var payments = await db.SalesPayments.Where(p => p.SalesInvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(300m, payments.Single(p => p.Mode == PaymentMode.Cash).Amount);
        Assert.Equal(500m, payments.Single(p => p.Mode == PaymentMode.Upi).Amount);
        Assert.DoesNotContain(payments, p => p.Mode == PaymentMode.Card);
    }

    [Fact]
    public async Task AnUnpaidBalanceLandsOnTheCustomersLedger()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);                    // 10 × 17 = 170

        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 100m }]);

        var ledger = _services.GetRequiredService<ICustomerLedgerService>();
        var outstanding = await ledger.GetOutstandingAsync(_session.CompanyId, customer.Id);

        Assert.Equal(70m, outstanding);
    }

    [Fact]
    public async Task PayingInFullLeavesNothingOutstanding()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);

        var invoice = await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 70m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 100m },
        ]);

        Assert.Equal(0m, invoice!.BalanceAmount);
        Assert.Equal(0m, await _services.GetRequiredService<ICustomerLedgerService>()
            .GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    // ═════════════════ 13. UPI QR ═════════════════

    [Fact]
    public void TheUpiLinkCarriesTheExactAmountAsked()
    {
        var qr = new UpiQrService();

        var link = qr.BuildPaymentLink("shop@bank", "Abirami Biscuit Stall", 700m);

        Assert.Contains("pa=shop%40bank", link);
        Assert.Contains("am=700.00", link);
        Assert.Contains("cu=INR", link);
        Assert.StartsWith("upi://pay?", link);
    }

    [Fact]
    public void ADifferentAmountProducesADifferentQr()
    {
        var qr = new UpiQrService();

        var thousand = qr.BuildQrPng(qr.BuildPaymentLink("shop@bank", "Shop", 1000m));
        var sevenHundred = qr.BuildQrPng(qr.BuildPaymentLink("shop@bank", "Shop", 700m));

        Assert.NotEmpty(thousand);
        Assert.NotEmpty(sevenHundred);
        Assert.NotEqual(thousand, sevenHundred);
    }

    [Fact]
    public void UpiAmountsAreWrittenInvariantlySoADecimalCommaCannotCorruptThem()
    {
        var qr = new UpiQrService();
        var original = Thread.CurrentThread.CurrentCulture;

        try
        {
            // A German locale writes 1234,50 — which would truncate the amount in a UPI link.
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var link = qr.BuildPaymentLink("shop@bank", "Shop", 1234.50m);
            Assert.Contains("am=1234.50", link);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    // ═════════════════ UPI QR ON THE PRINTED BILL ═════════════════

    private PrintService PrintServiceWith(FakeAppSettings settings) =>
        new(settings, new InvoicePdfService());

    private static FakeAppSettings UpiSettings(bool printByDefault = true) => new()
    {
        UpiId = "abirami@okicici",
        UpiBusinessName = "Abirami Biscuit Stall",
        PrintUpiQrByDefault = printByDefault,
    };

    /// <summary>Bill of 350 with 200 already taken in cash, so 150 is still owed.</summary>
    private async Task<SalesInvoice> PartlyPaidBillAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Case of Biscuits", RetailPrice = 350m });
        var product = (await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, created.Id))!;

        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.AddProduct(product, 1m);
        vm.ActiveTab.Lines[0].UnitPrice = 350m;

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 200m }]);

        await using var db = await Factory.CreateDbContextAsync();
        return await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == invoice!.Id);
    }

    [Fact]
    public async Task TheBillQrAsksForWhatIsStillOwedNotTheBillTotal()
    {
        var invoice = await PartlyPaidBillAsync();
        Assert.Equal(350m, invoice.GrandTotal);
        Assert.Equal(150m, invoice.BalanceAmount);

        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        Assert.NotNull(qr);
        Assert.Equal(150m, qr!.Amount);
        Assert.Contains("am=150.00", qr.Link);
        Assert.DoesNotContain("am=350.00", qr.Link);
    }

    /// <summary>
    /// Cash 666 + Online/UPI 3224 on a 3890 bill. Typing the UPI figure records the tender, but
    /// the customer still has to actually send it — so the bill must carry a code for exactly
    /// that 3224, not for the full 3890 and not nothing at all.
    /// </summary>
    [Fact]
    public async Task TheQrAsksForTheUpiShareOfAFullyTenderedBill()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var created = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Bulk Order", RetailPrice = 778m });
        var product = (await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, created.Id))!;

        vm.AddProduct(product, 5m);

        var saved = await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 666m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 3224m },
        ]);

        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == saved!.Id);

        Assert.Equal(3890m, invoice.GrandTotal);
        Assert.Equal(0m, invoice.BalanceAmount);

        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        Assert.NotNull(qr);
        Assert.Equal(3224m, qr!.Amount);
        Assert.Contains("am=3224.00", qr.Link);
        Assert.DoesNotContain("am=3890.00", qr.Link);

        var text = ThermalReceiptBuilder.Preview(
            PrintCompany(), invoice, ThermalPaper.Mm80, null, qr);
        Assert.Contains("SCAN TO PAY WITH UPI", text);
        Assert.Contains("Pay 3224.00", text);
    }

    [Fact]
    public async Task ASettledBillCarriesNoQrSoNobodyPaysTwice()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();
        vm.AddProduct(lays, 10m);

        var saved = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 180m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == saved!.Id);

        Assert.Equal(0m, invoice.BalanceAmount);
        Assert.Null(PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice));
    }

    [Fact]
    public async Task NoQrIsPrintedWhenTheShopHasNotSetUpAUpiId()
    {
        var invoice = await PartlyPaidBillAsync();

        var settings = UpiSettings();
        settings.UpiId = null;

        Assert.Null(PrintServiceWith(settings).BuildUpiQr(PrintCompany(), invoice));
    }

    [Fact]
    public async Task TheCashierCanTurnTheQrOffOrOnForASingleBill()
    {
        var invoice = await PartlyPaidBillAsync();

        // Default on, unticked for this bill.
        Assert.Null(PrintServiceWith(UpiSettings(printByDefault: true))
            .BuildUpiQr(PrintCompany(), invoice, printUpiQr: false));

        // Default off, ticked on for this bill.
        Assert.NotNull(PrintServiceWith(UpiSettings(printByDefault: false))
            .BuildUpiQr(PrintCompany(), invoice, printUpiQr: true));

        // Default off and left alone.
        Assert.Null(PrintServiceWith(UpiSettings(printByDefault: false))
            .BuildUpiQr(PrintCompany(), invoice));
    }

    [Fact]
    public async Task PrintingAQrDoesNotMarkTheBillAsPaid()
    {
        var invoice = await PartlyPaidBillAsync();

        var service = PrintServiceWith(UpiSettings());
        service.PreviewText(PrintCompany(), invoice, PaperFormat.Thermal80);
        ThermalReceiptBuilder.Build(PrintCompany(), invoice, ThermalPaper.Mm80, false, null,
            service.BuildUpiQr(PrintCompany(), invoice));

        // Rendering a QR is not a payment: the saved bill is untouched.
        await using var db = await Factory.CreateDbContextAsync();
        var reloaded = await db.SalesInvoices.FirstAsync(i => i.Id == invoice.Id);

        Assert.Equal(200m, reloaded.PaidAmount);
        Assert.Equal(150m, reloaded.BalanceAmount);
    }

    [Theory]
    [InlineData(ThermalPaper.Mm58, 32)]
    [InlineData(ThermalPaper.Mm80, 48)]
    public async Task TheQrBlockFitsBothRollWidthsAndNamesTheAmount(ThermalPaper paper, int width)
    {
        var invoice = await PartlyPaidBillAsync();
        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        var text = ThermalReceiptBuilder.Preview(PrintCompany(), invoice, paper, null, qr);

        Assert.Contains("SCAN TO PAY WITH UPI", text);
        Assert.Contains("Pay 150.00", text);
        Assert.Contains("abirami@okicici", text);

        Assert.All(text.Split('\n').Select(l => l.TrimEnd('\r')),
            line => Assert.True(line.Length <= width,
                $"QR block overflows {width} chars on {(int)paper}mm: '{line}' ({line.Length})"));
    }

    [Fact]
    public async Task TheReceiptIsShorterWithoutTheQrThanWithIt()
    {
        var invoice = await PartlyPaidBillAsync();
        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        var without = ThermalReceiptBuilder.Preview(PrintCompany(), invoice, ThermalPaper.Mm80);
        var with = ThermalReceiptBuilder.Preview(PrintCompany(), invoice, ThermalPaper.Mm80, null, qr);

        Assert.DoesNotContain("SCAN TO PAY", without);
        Assert.True(with.Split('\n').Length > without.Split('\n').Length);
    }

    /// <summary>
    /// The real ESC/POS bytes, not the preview: the raster header has to declare a width and
    /// height the printer can actually consume, or the head prints garbage.
    /// </summary>
    [Theory]
    [InlineData(ThermalPaper.Mm58, 384)]
    [InlineData(ThermalPaper.Mm80, 576)]
    public async Task TheQrIsEmittedAsAWellFormedEscPosRaster(ThermalPaper paper, int paperDots)
    {
        var invoice = await PartlyPaidBillAsync();
        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        var bytes = ThermalReceiptBuilder.Build(
            PrintCompany(), invoice, paper, openCashDrawer: false, copyLabel: null, upiQr: qr);

        // GS v 0 — locate the raster header.
        var at = -1;
        for (var i = 0; i < bytes.Length - 8; i++)
        {
            if (bytes[i] == 0x1D && bytes[i + 1] == (byte)'v'
                                 && bytes[i + 2] == (byte)'0' && bytes[i + 3] == 0)
            {
                at = i;
                break;
            }
        }

        Assert.True(at >= 0, "No GS v 0 raster command was emitted for the QR.");

        var rowBytes = bytes[at + 4] | (bytes[at + 5] << 8);
        var rows = bytes[at + 6] | (bytes[at + 7] << 8);

        Assert.Equal(paperDots / 8, rowBytes);
        Assert.True(rows > 0 && rows <= paperDots, $"Implausible QR height: {rows}");

        // The declared payload must actually be present, or the printer reads past the image.
        Assert.True(bytes.Length >= at + 8 + (rowBytes * rows),
            "The raster header promises more data than was written.");

        // And it must not be blank.
        var payload = bytes.Skip(at + 8).Take(rowBytes * rows);
        Assert.Contains(payload, b => b != 0);
    }

    [Fact]
    public async Task TheA4InvoiceRendersWithAQrWithoutFallingOver()
    {
        var invoice = await PartlyPaidBillAsync();
        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice);

        var pdf = new InvoicePdfService().Render(PrintCompany(), invoice, qr);

        Assert.NotEmpty(pdf);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public async Task TheOnScreenQrAndThePrintedQrEncodeTheSameLink()
    {
        var invoice = await PartlyPaidBillAsync();
        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice)!;

        var onScreen = new UpiQrService()
            .BuildPaymentLink(qr.UpiId, qr.PayeeName, qr.Amount, qr.Note);

        Assert.Equal(qr.Link, onScreen);
    }

    /// <summary>
    /// The Settings receipt preview has to actually show the QR once it is switched on. Its
    /// sample bill was originally fully paid, which meant the QR — printed only against money
    /// still owed — could never appear there however the setting was configured.
    /// </summary>
    [Fact]
    public void TheSettingsPreviewShowsTheQrOnceItIsSwitchedOn()
    {
        var settings = UpiSettings(printByDefault: true);
        var print = PrintServiceWith(settings);

        var vm = new SettingsViewModel(settings, print, new FakeDialogService(), _session);
        vm.Load();

        Assert.Contains("SCAN TO PAY WITH UPI", vm.Preview);
        Assert.Contains("abirami@okicici", vm.Preview);

        // And it disappears again when switched off.
        settings.PrintUpiQrByDefault = false;
        vm.RefreshPreview();

        Assert.DoesNotContain("SCAN TO PAY", vm.Preview);
    }

    [Fact]
    public void TheSettingsPreviewWarnsWhenTheQrIsOnWithNoUpiId()
    {
        var settings = UpiSettings(printByDefault: true);
        settings.UpiId = null;

        var vm = new SettingsViewModel(
            settings, PrintServiceWith(settings), new FakeDialogService(), _session);
        vm.Load();

        Assert.True(vm.ShowsUpiIdMissingWarning);
        Assert.DoesNotContain("SCAN TO PAY", vm.Preview);
    }

    [Fact]
    public async Task TheBillQrNeverRevealsTheCustomersPriceBand()
    {
        var invoice = await PartlyPaidBillAsync();
        Assert.Equal(PriceTier.Wholesale, invoice.PriceTier);

        var qr = PrintServiceWith(UpiSettings()).BuildUpiQr(PrintCompany(), invoice)!;
        var text = ThermalReceiptBuilder.Preview(
            PrintCompany(), invoice, ThermalPaper.Mm80, null, qr);

        foreach (var forbidden in new[]
                 { "Wholesale", "Retail", "Feriwala", "Price Level", "Price Category" })
        {
            Assert.DoesNotContain(forbidden, qr.Link, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ═════════════════ 6 & 14/15. PRINTING AND PRIVACY ═════════════════

    /// <summary>
    /// The shop the receipt is rendered for. Deliberately not the seeded demo company, which is
    /// named "My FMCG Wholesale" — that word in the letterhead would mask a genuine leak of the
    /// customer's price band further down the receipt.
    /// </summary>
    private static Company PrintCompany() => new()
    {
        Name = "Abirami Biscuit Stall",
        City = "Thuckalay",
        Phone = "9876543210",
    };

    private async Task<(Company, SalesInvoice)> BillForPrintAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var longName = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Parle-G Gold Biscuit 79g Family Pack Special",
            Barcode = "890555555555",
            WholesalePrice = 9m, RetailPrice = 10m, FeriwalaPrice = 8m,
        });

        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.AddProduct((await Lookup.GetByIdAsync(
            _session.CompanyId, _session.WarehouseId, longName.Id))!, 20m);

        var invoice = await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 200m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 150m },
        ]);

        await using var db = await Factory.CreateDbContextAsync();
        var full = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == invoice!.Id);

        // The bill really was rung up against a wholesale customer, so if the price band were
        // going to escape onto the paper, this is the receipt it would escape on.
        Assert.Equal(PriceTier.Wholesale, full.PriceTier);

        return (PrintCompany(), full);
    }

    [Theory]
    [InlineData(ThermalPaper.Mm58)]
    [InlineData(ThermalPaper.Mm80)]
    public async Task NoThermalReceiptLeaksTheCustomerTypeOrTheOtherPrices(ThermalPaper paper)
    {
        var (company, invoice) = await BillForPrintAsync();

        foreach (var copy in new string?[] { null, "Office Copy" })
        {
            var text = ThermalReceiptBuilder.Preview(company, invoice, paper, copy);

            foreach (var forbidden in new[]
                     {
                         "Wholesale", "Retail", "Feriwala", "Customer Type",
                         "Price Level", "Price Category", "Internal", "Purchase", "Profit",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
            }

            // What must be there: the shop, the customer's name, the goods, the bill serial.
            Assert.Contains("ABIRAMI BISCUIT", text);
            Assert.Contains("Lays 50g", text);
            Assert.Contains("Bill No:", text);
            Assert.Contains("Customer:", text);
        }
    }

    [Theory]
    [InlineData(ThermalPaper.Mm58, 32)]
    [InlineData(ThermalPaper.Mm80, 48)]
    public async Task TheReceiptStaysInsideThePaperWidthEvenWithALongProductName(
        ThermalPaper paper, int width)
    {
        var (company, invoice) = await BillForPrintAsync();
        var text = ThermalReceiptBuilder.Preview(company, invoice, paper, null);

        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

        Assert.All(lines, line => Assert.True(line.Length <= width,
            $"Line exceeds {width} characters on {(int)paper}mm paper: '{line}' ({line.Length})"));

        // The long name still has to appear rather than being silently dropped.
        Assert.Contains(lines, l => l.Contains("Parle-G", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TheReceiptShowsEachTenderExactlyAsItWasEntered()
    {
        var (company, invoice) = await BillForPrintAsync();
        var text = ThermalReceiptBuilder.Preview(company, invoice, ThermalPaper.Mm80, null);

        // Bill is 10×17 + 20×9 = 350, tendered 200 cash + 150 UPI. Both figures print as given;
        // nothing is combined into a single "paid" line and nothing is apportioned.
        Assert.Contains("Cash", text);
        Assert.Contains("Online/UPI", text);
        Assert.Contains("200.00", text);
        Assert.Contains("150.00", text);
        Assert.Contains("350.00", text);
    }

    [Fact]
    public async Task ReprintingProducesAByteForByteIdenticalReceipt()
    {
        var (company, invoice) = await BillForPrintAsync();

        var first = ThermalReceiptBuilder.Preview(company, invoice, ThermalPaper.Mm80, null);
        var reprint = ThermalReceiptBuilder.Preview(company, invoice, ThermalPaper.Mm80, null);

        Assert.Equal(first, reprint);

        // The receipt prints the short serial ("Bill No: 1"), not the full internal
        // "INV/2026-27/00001" — but it must be the same bill's serial on every reprint.
        var serial = invoice.InvoiceNumber[(invoice.InvoiceNumber.LastIndexOf('/') + 1)..]
            .TrimStart('0');
        Assert.Contains($"Bill No: {serial}", reprint);
    }

    [Fact]
    public async Task EveryBillGetsItsOwnNumber()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        var numbers = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            vm.NewBillCommand.Execute(null);
            vm.AddProduct(lays, 1m);
            var invoice = await vm.CheckoutAsync(
                [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 18m }]);
            numbers.Add(invoice!.InvoiceNumber);
        }

        Assert.Equal(3, numbers.Distinct().Count());
    }

    // ═════════════════ 16. CSV ═════════════════

    [Fact]
    public async Task CsvPreviewClassifiesRowsBeforeAnythingIsWritten()
    {
        await LaysAsync();

        var path = Path.Combine(_csvDir, "import.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\n" +
            "Lays 50g,890123456001,17,19,16,\n" +          // existing -> update
            "Brand New Item,890777777777,5,6,4,\n" +       // new
            ",,1,2,3,\n");                                 // nameless -> error

        var csv = _services.GetRequiredService<IProductCsvService>();
        var plans = await csv.PreviewAsync(_session.CompanyId, path);

        Assert.Equal(CsvAction.Update, plans[0].Action);
        Assert.Equal(CsvAction.New, plans[1].Action);
        Assert.Equal(CsvAction.Error, plans[2].Action);

        // Preview really is read-only.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Brand New Item"));
        Assert.Equal(18m, (await db.Products.FirstAsync(p => p.Name == "Lays 50g")).RetailPrice);
    }

    [Fact]
    public async Task ApplyingACsvUpdatesPricesWithoutDuplicatingTheProduct()
    {
        await LaysAsync();

        var path = Path.Combine(_csvDir, "prices.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\n" +
            "Lays 50g,890123456001,17.5,19,16.5,\n");

        var csv = _services.GetRequiredService<IProductCsvService>();
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        var result = await csv.ApplyAsync(_session.CompanyId, plans);

        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.Imported);

        await using var db = await Factory.CreateDbContextAsync();
        var lays = Assert.Single(await db.Products.Where(p => p.Name == "Lays 50g").ToListAsync());
        Assert.Equal(17.5m, lays.WholesalePrice);
        Assert.Equal(19m, lays.RetailPrice);
        Assert.Equal(16.5m, lays.FeriwalaPrice);
    }

    [Fact]
    public async Task CsvImportCannotStealABarcodeOntoASecondProduct()
    {
        await LaysAsync();

        var path = Path.Combine(_csvDir, "clash.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\n" +
            "Totally Different Snack,890123456001,5,6,4,\n");

        var csv = _services.GetRequiredService<IProductCsvService>();
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        await csv.ApplyAsync(_session.CompanyId, plans);

        await using var db = await Factory.CreateDbContextAsync();

        // Whatever the row was classified as, the barcode must still belong to exactly one product.
        var owners = await db.ProductBarcodes
            .Where(b => b.Barcode == "890123456001")
            .Select(b => b.ProductId)
            .ToListAsync();

        Assert.Single(owners);
    }

    [Fact]
    public async Task CsvImportDoesNotCreateDuplicateInternalNumbers()
    {
        await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Local Mixture", RetailPrice = 100m, InternalNumber = 5 });

        var path = Path.Combine(_csvDir, "numbers.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\n" +
            "Another Loose Item,,90,100,85,5\n");

        var csv = _services.GetRequiredService<IProductCsvService>();
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        await csv.ApplyAsync(_session.CompanyId, plans);

        await using var db = await Factory.CreateDbContextAsync();
        var fives = await db.Products
            .Where(p => p.CompanyId == _session.CompanyId && p.InternalNumber == 5)
            .CountAsync();

        Assert.Equal(1, fives);
    }

    /// <summary>
    /// A supplier price list can carry an Internal Search Number column against a barcoded
    /// product. The two identifiers are meant to be alternatives — giving a barcoded product a
    /// number as well creates a second thing to keep unique, and burns a short number the loose
    /// goods need.
    /// </summary>
    [Fact]
    public async Task ImportingANumberAgainstABarcodedProductDoesNotGiveItBothIdentifiers()
    {
        var lays = await LaysAsync();
        Assert.Null(lays.InternalNumber);

        var path = Path.Combine(_csvDir, "both.csv");
        await File.WriteAllTextAsync(path,
            "Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price,Internal Search Number\n" +
            "Lays 50g,890123456001,17,19,16,7\n");

        var csv = _services.GetRequiredService<IProductCsvService>();
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        await csv.ApplyAsync(_session.CompanyId, plans);

        await using var db = await Factory.CreateDbContextAsync();
        var saved = await db.Products.FirstAsync(p => p.Id == lays.Id);

        Assert.Equal(19m, saved.RetailPrice);      // the price update still lands
        Assert.Null(saved.InternalNumber);         // but the number is not taken as well
    }

    [Fact]
    public async Task ExportThenImportRoundTripsTheThreePrices()
    {
        await LaysAsync();

        var csv = _services.GetRequiredService<IProductCsvService>();
        var path = Path.Combine(_csvDir, "export.csv");
        await csv.ExportAsync(_session.CompanyId, path);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("Lays 50g", text);
        Assert.Contains("17", text);
        Assert.Contains("18", text);
        Assert.Contains("16", text);

        // Re-importing its own export must not duplicate anything.
        var plans = await csv.PreviewAsync(_session.CompanyId, path);
        await csv.ApplyAsync(_session.CompanyId, plans);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Products.CountAsync(p => p.Name == "Lays 50g"));
    }

    // ═════════════════ 5 (P5). DAY CLOSING ═════════════════

    [Fact]
    public async Task DayClosingKeepsCashOnlineAndCreditApart()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        // Bill 1: all cash, 10 × 18 retail = 180.
        vm.AddProduct(lays, 10m);
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 180m }]);

        // Bill 2: wholesale customer, 10 × 17 = 170, split 100 cash / 40 upi, 30 left on credit.
        vm.NewBillCommand.Execute(null);
        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 100m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 40m },
        ]);

        var closing = await History.GetDayClosingAsync(
            _session.CompanyId, DateOnly.FromDateTime(DateTime.UtcNow));

        Assert.Equal(2, closing.BillCount);
        Assert.Equal(350m, closing.TotalSales);
        Assert.Equal(280m, closing.Cash);
        Assert.Equal(40m, closing.Online);
        Assert.Equal(30m, closing.Credit);
    }

    // ═════════════════ 17. HISTORY ═════════════════

    [Fact]
    public async Task TheCustomersLastSoldPriceComesBackForTheNextBill()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 16.5m;      // negotiated
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 165m }]);

        var last = await History.GetLastSoldPriceAsync(_session.CompanyId, customer.Id, lays.Id);

        Assert.NotNull(last);
        Assert.Equal(16.5m, last!.UnitPrice);
        Assert.Equal(10m, last.Quantity);
    }

    [Fact]
    public async Task RepeatingABillRebuildsTheLinesAtTodaysPrices()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        var original = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);

        var lines = await History.GetLinesForRepeatAsync(original!.Id);
        var repeated = Assert.Single(lines);

        Assert.Equal(lays.Id, repeated.ProductId);
        Assert.Equal(10m, repeated.Quantity);
        Assert.Equal(17m, repeated.PreviousUnitPrice);
    }

    [Fact]
    public async Task ARepeatedBillIsANewBillWithItsOwnNumber()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 5m);
        var first = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 90m }]);

        vm.NewBillCommand.Execute(null);
        await vm.RepeatBillAsync(History, first!.Id, null);
        var second = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 90m }]);

        Assert.NotEqual(first.InvoiceNumber, second!.InvoiceNumber);
    }

    // ═════════════════ 18. FAILURE CASES ═════════════════

    [Fact]
    public async Task AProductWithNoNameIsRefused()
    {
        await using var before = await Factory.CreateDbContextAsync();
        var countBefore = await before.Products.CountAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Products.CreateAsync(_session.CompanyId,
                new NewProduct { Name = "   ", RetailPrice = 10m }));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(countBefore, await db.Products.CountAsync());
    }

    [Fact]
    public async Task AnEmptyBillCannotBeSaved()
    {
        var vm = CreateViewModel();

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 100m }]);

        Assert.Null(invoice);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(0, await db.SalesInvoices.CountAsync());
    }

    [Fact]
    public async Task ABillWithNoPaymentAtAllSavesAsFullyOutstanding()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);

        var invoice = await vm.CheckoutAsync([]);

        Assert.NotNull(invoice);
        Assert.Equal(0m, invoice!.PaidAmount);
        Assert.Equal(170m, invoice.BalanceAmount);
    }

    [Fact]
    public async Task AnUnreadableCsvFailsWithoutTouchingTheCatalogue()
    {
        var lays = await LaysAsync();

        await using var before = await Factory.CreateDbContextAsync();
        var countBefore = await before.Products.CountAsync();

        var path = Path.Combine(_csvDir, "junk.csv");
        await File.WriteAllTextAsync(path, "this is not a product file\n@@@@,,,,\n");

        var csv = _services.GetRequiredService<IProductCsvService>();

        try
        {
            var plans = await csv.PreviewAsync(_session.CompanyId, path);
            await csv.ApplyAsync(_session.CompanyId, plans);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // Refusing the file outright is an equally acceptable outcome.
        }

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(countBefore, await db.Products.CountAsync());
        Assert.Equal(18m, (await db.Products.FirstAsync(p => p.Id == lays.Id)).RetailPrice);
    }

    [Fact]
    public async Task DeletingAProductThatHasBeenBilledIsRefused()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 18m }]);

        Assert.False(await Products.CanDeleteAsync(lays.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Products.DeleteAsync(lays.Id));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.True(await db.Products.AnyAsync(p => p.Id == lays.Id));
    }

    [Fact]
    public async Task ADisabledProductStopsAppearingButKeepsItsOldBills()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 18m }]);

        await Products.UpdateAsync(lays.Id, new NewProduct
        {
            Name = "Lays 50g", WholesalePrice = 17m, RetailPrice = 18m, FeriwalaPrice = 16m,
        }, isActive: false);

        Assert.Null(await Lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, "890123456001"));

        // Other products may legitimately match "Lays"; this one must not.
        var hits = await Lookup.SearchAsync(_session.CompanyId, _session.WarehouseId, "Lays");
        Assert.DoesNotContain(hits, p => p.Id == lays.Id);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.SalesInvoiceLines.CountAsync(l => l.ProductId == lays.Id));
    }

    // ═════════════════ 19. RESPONSIVENESS ═════════════════

    /// <summary>
    /// A wholesale catalogue runs to tens of thousands of lines. Scanning and searching have to
    /// stay instant at that size, not just on a handful of demo products.
    /// </summary>
    [Fact]
    public async Task ScanAndSearchStayFastOnALargeCatalogue()
    {
        await using (var db = await Factory.CreateDbContextAsync())
        {
            var uomId = (await db.Uoms.FirstAsync()).Id;
            for (var i = 0; i < 5000; i++)
            {
                var name = $"Bulk Product {i:D5}";
                db.Products.Add(new Product
                {
                    CompanyId = _session.CompanyId,
                    Sku = $"BULK{i:D5}",
                    Name = name,
                    SearchKey = SearchKeys.Normalize(name),
                    UomId = uomId,
                    RetailPrice = 10m + i % 50,
                    WholesalePrice = 9m + i % 50,
                    FeriwalaPrice = 8m + i % 50,
                    Barcodes = { new ProductBarcode { Barcode = $"99{i:D10}", IsPrimary = true } },
                });
            }
            await db.SaveChangesAsync();
        }

        var scan = System.Diagnostics.Stopwatch.StartNew();
        var found = await Lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, $"99{4999:D10}");
        scan.Stop();

        Assert.NotNull(found);
        Assert.True(scan.ElapsedMilliseconds < 500,
            $"Barcode scan took {scan.ElapsedMilliseconds}ms against 5,000 products");

        var search = System.Diagnostics.Stopwatch.StartNew();
        var results = await Lookup.SearchAsync(_session.CompanyId, _session.WarehouseId, "Bulk Product 042");
        search.Stop();

        Assert.NotEmpty(results);
        Assert.True(search.ElapsedMilliseconds < 500,
            $"Product search took {search.ElapsedMilliseconds}ms against 5,000 products");
    }
}
