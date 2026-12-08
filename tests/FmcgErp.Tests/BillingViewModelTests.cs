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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Covers the counter rules that matter: tabs stay independent, nothing blocks a sale, and a
/// rate edited on a bill never leaks back into the catalogue.
/// </summary>
public class BillingViewModelTests : IAsyncLifetime
{
    private const string LaysBarcode = "8901234500059";  // MRP 20, wholesale 17
    private const string FarsanBarcode = "8901234500264"; // loose sev, 260/kg

    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;
    private FakeDialogService _dialogs = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-bill-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalNumberService, InternalNumberService>();
        services.AddSingleton<IProductService, ProductService>();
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

        _dialogs = new FakeDialogService();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private FakeAppSettings _appSettings = null!;

    private BillingViewModel CreateViewModel()
    {
        _appSettings = new FakeAppSettings();
        return new BillingViewModel(
            _services.GetRequiredService<IProductLookupService>(),
            _services.GetRequiredService<IPricingService>(),
            _services.GetRequiredService<IBillingService>(),
            new FakePrintService(),
            _dialogs,
            _session,
            _appSettings,
            new HeldBillService(Factory),
            Factory);
    }

    /// <summary>A view-model whose repeat-scan behaviour has been switched off.</summary>
    private BillingViewModel CreateViewModelWithoutScanMerge()
    {
        _appSettings = new FakeAppSettings { ScanIncrementsQuantity = false };
        return new BillingViewModel(
            _services.GetRequiredService<IProductLookupService>(),
            _services.GetRequiredService<IPricingService>(),
            _services.GetRequiredService<IBillingService>(),
            new FakePrintService(),
            _dialogs,
            _session,
            _appSettings,
            new HeldBillService(Factory),
            Factory);
    }

    private async Task<ProductLookup> ProductAsync(string barcode) =>
        (await _services.GetRequiredService<IProductLookupService>()
            .FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, barcode))!;

    // ───────────────────────── tabs ─────────────────────────

    [Fact]
    public void ABillIsAlreadyOpenOnArrival()
    {
        var vm = CreateViewModel();

        Assert.Single(vm.Tabs);
        Assert.NotNull(vm.ActiveTab);
        Assert.True(vm.ActiveTab!.IsActive);
        Assert.True(vm.ActiveTab.IsEmpty);
    }

    [Fact]
    public async Task TabsNeverShareLinesCustomersOrTotals()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await ProductAsync(LaysBarcode);
        var sev = await ProductAsync(FarsanBarcode);

        // Customer 1 is buying chips.
        vm.AddProduct(lays, 3m);
        var first = vm.ActiveTab!;

        // Customer 1 is slow, so park them and serve the next.
        vm.NewBill();
        var second = vm.ActiveTab!;
        vm.AddProduct(sev, 1m);

        Assert.NotSame(first, second);
        Assert.Single(first.Lines);
        Assert.Single(second.Lines);
        Assert.Equal(60m, first.Total);   // 3 x 20
        Assert.Equal(260m, second.Total); // 1 kg at 260

        // Setting a customer on one bill must not touch the other.
        second.Customer = vm.Customers.First(c => c.Type == PartyType.Customer);
        Assert.Null(first.Customer);
    }

    [Fact]
    public void HoldingABillParksItAndOpensAFreshOne()
    {
        var vm = CreateViewModel();
        var product = new ProductLookup { Id = 0, Name = "x" };

        vm.ActiveTab!.Add(new BillLineViewModel("Item", 10m, 1m));
        var held = vm.ActiveTab;

        vm.HoldBillCommand.Execute(null);

        Assert.Equal(BillStatus.Held, held.Status);
        Assert.True(held.IsHeld);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.NotSame(held, vm.ActiveTab);
        Assert.True(vm.ActiveTab!.IsEmpty);
    }

    [Fact]
    public void CyclingMovesThroughTabsAndWrapsAround()
    {
        var vm = CreateViewModel();
        vm.NewBill();
        vm.NewBill();

        var (a, b, c) = (vm.Tabs[0], vm.Tabs[1], vm.Tabs[2]);
        vm.ActiveTab = a;

        vm.NextBillCommand.Execute(null);
        Assert.Same(b, vm.ActiveTab);

        vm.NextBillCommand.Execute(null);
        Assert.Same(c, vm.ActiveTab);

        // Wraps rather than stopping at the end.
        vm.NextBillCommand.Execute(null);
        Assert.Same(a, vm.ActiveTab);

        vm.PreviousBillCommand.Execute(null);
        Assert.Same(c, vm.ActiveTab);
    }

    [Fact]
    public void ClosingTheLastTabStillLeavesABillOpen()
    {
        var vm = CreateViewModel();

        vm.CloseBillCommand.Execute(vm.ActiveTab);

        // The counter must never be left with nowhere to scan.
        Assert.Single(vm.Tabs);
        Assert.NotNull(vm.ActiveTab);
    }

    [Fact]
    public void ClosingATabWithItemsAsksFirstAndCancelKeepsIt()
    {
        var vm = CreateViewModel();
        vm.ActiveTab!.Add(new BillLineViewModel("Rice", 60m, 2m));
        vm.NewBill();

        var withItems = vm.Tabs[0];
        _dialogs.ConfirmAnswer = false;

        vm.CloseBillCommand.Execute(withItems);
        Assert.Contains(withItems, vm.Tabs);

        _dialogs.ConfirmAnswer = true;
        vm.CloseBillCommand.Execute(withItems);
        Assert.DoesNotContain(withItems, vm.Tabs);
    }

    [Fact]
    public void ClosingAnEmptyTabDoesNotNag()
    {
        var vm = CreateViewModel();
        vm.NewBill();

        var empty = vm.Tabs[1];
        vm.CloseBillCommand.Execute(empty);

        Assert.Empty(_dialogs.Messages);
        Assert.Single(vm.Tabs);
    }

    // ───────────────────────── quick sale ─────────────────────────

    [Fact]
    public void QuickSaleNeedsOnlyAPriceAndQuantity()
    {
        var vm = CreateViewModel();

        vm.QuickSaleName = "";
        vm.QuickSalePrice = "25";
        vm.QuickSaleQuantity = "5";
        vm.AddQuickSaleCommand.Execute(null);

        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.True(line.IsQuickSale);
        Assert.Null(line.ProductId);
        Assert.Equal("", line.Name);
        Assert.Equal("Item", line.DisplayName);
        Assert.Equal(125m, vm.ActiveTab.Total);
    }

    [Fact]
    public void QuickSaleWithoutAPriceIsRefusedButNothingBreaks()
    {
        var vm = CreateViewModel();

        vm.QuickSalePrice = "";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSaleCommand.Execute(null);

        Assert.Empty(vm.ActiveTab!.Lines);
        Assert.NotEmpty(_dialogs.Messages);
    }

    [Fact]
    public async Task NormalAndQuickSaleItemsLiveOnTheSameBill()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);

        vm.AddProduct(lays, 10m);              // 10 x 20 = 200

        vm.QuickSaleName = "";
        vm.QuickSalePrice = "25";
        vm.QuickSaleQuantity = "5";            // 5 x 25 = 125
        vm.AddQuickSaleCommand.Execute(null);

        Assert.Equal(2, vm.ActiveTab!.Lines.Count);
        Assert.Equal(325m, vm.ActiveTab.Total);
    }

    // ───────────────────────── lines ─────────────────────────

    [Fact]
    public async Task ScanningTheSameItemTwiceMergesIntoOneLine()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);

        vm.AddProduct(lays, 2m);
        vm.AddProduct(lays, 3m);

        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal(5m, line.Quantity);
        Assert.Equal(100m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task EveryBarcodeOnAProductRingsUpTheSameItem()
    {
        var products = _services.GetRequiredService<IProductService>();
        var lookup = _services.GetRequiredService<IProductLookupService>();

        // One product, four different codes â€” pouch, box, case, and a re-labelled batch.
        var lays = await ProductAsync(LaysBarcode);
        foreach (var code in new[] { "890123456001", "890123456002", "890123456003" })
            await products.AddBarcodeAsync(_session.CompanyId, lays.Id, code);

        var vm = CreateViewModel();

        foreach (var code in new[] { LaysBarcode, "890123456001", "890123456002", "890123456003" })
        {
            var scanned = await lookup.FindByBarcodeAsync(
                _session.CompanyId, _session.WarehouseId, code);

            Assert.NotNull(scanned);
            Assert.Equal(lays.Id, scanned!.Id);
            vm.AddProduct(scanned, 1m);
        }

        // Four scans of the same product collapse into one line of quantity 4.
        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal(4m, line.Quantity);
        Assert.Equal(80m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task ABarcodeCannotBeStolenFromAnotherProduct()
    {
        var products = _services.GetRequiredService<IProductService>();
        var parle = await ProductAsync("8901234500134");

        var ex = await Assert.ThrowsAsync<BarcodeInUseException>(() =>
            products.AddBarcodeAsync(_session.CompanyId, parle.Id, LaysBarcode));

        // The message has to name the culprit, or the user just creates a duplicate product.
        Assert.Contains("Lays American Style Cream Onion 52g", ex.Message);
        Assert.Contains("already assigned", ex.Message);
    }

    [Fact]
    public async Task RemovingThePrimaryBarcodePromotesAnother()
    {
        var products = _services.GetRequiredService<IProductService>();
        var lays = await ProductAsync(LaysBarcode);

        await products.AddBarcodeAsync(_session.CompanyId, lays.Id, "890123456009");

        var before = await products.GetBarcodesAsync(lays.Id);
        var primary = before.Single(b => b.IsPrimary);

        await products.RemoveBarcodeAsync(primary.Id);

        var after = await products.GetBarcodesAsync(lays.Id);
        Assert.Single(after);
        Assert.True(after[0].IsPrimary);
    }

    [Fact]
    public async Task TurningOffScanMergingGivesOneRowPerScan()
    {
        var vm = CreateViewModelWithoutScanMerge();
        var lays = await ProductAsync(LaysBarcode);

        vm.AddProduct(lays, 1m);
        vm.AddProduct(lays, 1m);
        vm.AddProduct(lays, 1m);

        Assert.Equal(3, vm.ActiveTab!.Lines.Count);
        Assert.Equal(60m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task EditingTheRateRepricesTheLineButNotTheProduct()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);

        vm.AddProduct(lays, 10m);
        var line = vm.ActiveTab!.Lines[0];
        Assert.Equal(20m, line.UnitPrice);

        // Knock it down to 18 for this customer only.
        line.UnitPrice = 18m;
        Assert.Equal(180m, vm.ActiveTab.Total);

        // The catalogue price is untouched.
        var reread = await ProductAsync(LaysBarcode);
        Assert.Equal(20m, reread.RetailPrice);
    }

    [Fact]
    public async Task LooseGoodsBillByFractionalWeight()
    {
        var vm = CreateViewModel();
        var sev = await ProductAsync(FarsanBarcode);

        vm.AddProduct(sev, 0.25m);

        Assert.Equal(65m, vm.ActiveTab!.Total);
    }

    [Fact]
    public async Task WholesaleCustomersGetTheWholesaleRate()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var shop = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.ActiveTab!.Customer = shop;

        var lays = await ProductAsync(LaysBarcode);
        vm.AddProduct(lays, 1m);

        // Seeded wholesale rate is 17.00 against a 20.00 MRP.
        Assert.Equal(PriceTier.Wholesale, vm.ActiveTab.PriceTier);
        Assert.Equal(17m, vm.ActiveTab.Lines[0].UnitPrice);
    }

    [Fact]
    public async Task GstOffMeansTheTotalIsSimplyPriceTimesQuantity()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);

        Assert.False(vm.IsGstEnabled);

        vm.AddProduct(lays, 3m);

        Assert.Equal(0m, vm.ActiveTab!.Cgst);
        Assert.Equal(0m, vm.ActiveTab.Sgst);
        Assert.Equal(60m, vm.ActiveTab.Total);
    }

    // ───────────────────────── checkout ─────────────────────────

    [Fact]
    public async Task CheckoutSavesTheBillAndMarksTheTabComplete()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);
        vm.AddProduct(lays, 3m);

        var tab = vm.ActiveTab!;
        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 60m }]);

        Assert.NotNull(invoice);
        Assert.Equal(60m, invoice!.GrandTotal);
        Assert.Equal(BillStatus.Completed, tab.Status);
        Assert.Equal(invoice.Id, tab.SavedInvoiceId);
        Assert.Contains("Bill", tab.Title);
    }

    /// <summary>
    /// Regression: the tender has to reach the saved invoice. It was once accepted by checkout
    /// and dropped on the floor, which recorded every cash sale as fully unpaid credit.
    /// </summary>
    [Fact]
    public async Task WhatTheCustomerPaidIsRecordedOnTheBill()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);
        vm.AddProduct(lays, 3m); // 60.00

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 60m }]);

        Assert.NotNull(invoice);
        Assert.Equal(60m, invoice!.PaidAmount);
        Assert.Equal(0m, invoice.BalanceAmount);

        await using var db = await Factory.CreateDbContextAsync();
        var payment = await db.SalesPayments.SingleAsync(p => p.SalesInvoiceId == invoice.Id);

        Assert.Equal(PaymentMode.Cash, payment.Mode);
        Assert.Equal(60m, payment.Amount);
    }

    [Fact]
    public async Task ASplitTenderIsRecordedAsSeparateRows()
    {
        var vm = CreateViewModel();
        var lays = await ProductAsync(LaysBarcode);
        vm.AddProduct(lays, 5m); // 100.00

        var invoice = await vm.CheckoutAsync(
        [
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 40m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 60m },
        ]);

        Assert.Equal(100m, invoice!.PaidAmount);
        Assert.Equal(0m, invoice.BalanceAmount);

        await using var db = await Factory.CreateDbContextAsync();
        var rows = await db.SalesPayments
            .Where(p => p.SalesInvoiceId == invoice.Id)
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, p => p.Mode == PaymentMode.Cash && p.Amount == 40m);
        Assert.Contains(rows, p => p.Mode == PaymentMode.Upi && p.Amount == 60m);
    }

    [Fact]
    public async Task AQuickSaleLineSavesWithNoProductAndMovesNoStock()
    {
        var vm = CreateViewModel();

        vm.QuickSalePrice = "25";
        vm.QuickSaleQuantity = "5";
        vm.AddQuickSaleCommand.Execute(null);

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 125m }]);

        Assert.NotNull(invoice);

        await using var db = await Factory.CreateDbContextAsync();
        var line = await db.SalesInvoiceLines.SingleAsync(l => l.SalesInvoiceId == invoice!.Id);

        Assert.Null(line.ProductId);
        Assert.True(line.IsQuickSale);
        Assert.Equal(125m, line.LineTotal);

        // Nothing to deduct: there is no product behind the line.
        Assert.False(await db.StockLedgers.AnyAsync(l => l.ReferenceId == invoice!.Id));
    }

    [Fact]
    public async Task SellingDoesNotRequireStockToHaveBeenEntered()
    {
        var vm = CreateViewModel();
        var products = _services.GetRequiredService<IProductService>();

        // Created with no opening stock at all.
        var created = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Unstocked Local Namkeen",
            RetailPrice = 40m,
        });

        var lookup = await _services.GetRequiredService<IProductLookupService>()
            .GetByIdAsync(_session.CompanyId, _session.WarehouseId, created.Id);

        Assert.Equal(0m, lookup!.StockOnHand);

        vm.AddProduct(lookup, 3m);
        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 120m }]);

        // The sale goes through and stock simply goes negative.
        Assert.NotNull(invoice);
        Assert.Equal(120m, invoice!.GrandTotal);

        await using var db = await Factory.CreateDbContextAsync();
        var onHand = await db.StockLevels
            .Where(s => s.ProductId == created.Id)
            .SumAsync(s => s.Quantity);
        Assert.Equal(-3m, onHand);
    }

    [Fact]
    public async Task CreditSaleLeavesTheBalanceOnTheCustomerLedger()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var shop = vm.Customers.First(c => c.Type == PartyType.Customer);
        vm.ActiveTab!.Customer = shop;

        var lays = await ProductAsync(LaysBarcode);
        vm.AddProduct(lays, 10m); // wholesale 17 x 10 = 170

        var invoice = await vm.CheckoutAsync(Array.Empty<BillDraftPayment>());

        Assert.NotNull(invoice);
        Assert.Equal(invoice!.GrandTotal, invoice.BalanceAmount);

        await using var db = await Factory.CreateDbContextAsync();
        var updated = await db.Parties.FirstAsync(p => p.Id == shop.Id);
        Assert.Equal(invoice.GrandTotal, updated.OutstandingBalance);
    }

    // ───────────────────────── products ─────────────────────────

    [Fact]
    public async Task AProductWithNoBarcodeGetsAShortInternalNumber()
    {
        var products = _services.GetRequiredService<IProductService>();
        var lookup = _services.GetRequiredService<IProductLookupService>();

        var first = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Loose Poha", RetailPrice = 55m });
        var second = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Loose Rava", RetailPrice = 48m });

        // Counting from 1, not a long generated barcode.
        Assert.Equal(1, first.InternalNumber);
        Assert.Equal(2, second.InternalNumber);

        // And no barcode row is invented for them.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.ProductBarcodes.AnyAsync(b => b.ProductId == first.Id));

        // Typing the number at the till finds the product.
        var found = await lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, "1");
        Assert.Equal(first.Id, found!.Id);
    }

    [Fact]
    public async Task AProductWithABarcodeGetsNoInternalNumber()
    {
        var products = _services.GetRequiredService<IProductService>();

        var product = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Branded Wafers", RetailPrice = 20m, Barcode = "8904444000011",
        });

        // The barcode identifies it; a second identifier would only be one more thing to keep
        // unique.
        Assert.Null(product.InternalNumber);
    }

    [Fact]
    public async Task TheOwnerCanChooseTheInternalNumber()
    {
        var products = _services.GetRequiredService<IProductService>();

        var product = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Local Mixture", RetailPrice = 25m, InternalNumber = 25,
        });

        Assert.Equal(25, product.InternalNumber);

        var found = await _services.GetRequiredService<IProductLookupService>()
            .FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "25");
        Assert.Equal(product.Id, found!.Id);
    }

    [Fact]
    public async Task TheNextNumberFillsTheLowestGap()
    {
        var products = _services.GetRequiredService<IProductService>();

        // Take 1, 2, 3, 5, 6 — leaving 4 free.
        foreach (var n in new[] { 1, 2, 3, 5, 6 })
        {
            await products.CreateAsync(_session.CompanyId, new NewProduct
            {
                Name = $"Loose Item {n}", RetailPrice = 10m, InternalNumber = n,
            });
        }

        var next = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Fills The Gap", RetailPrice = 10m });

        // 4, not 7 — short numbers are the whole point.
        Assert.Equal(4, next.InternalNumber);
    }

    [Fact]
    public async Task TwoProductsCannotShareAnInternalNumber()
    {
        var products = _services.GetRequiredService<IProductService>();

        await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Local Farsan", RetailPrice = 30m, InternalNumber = 3,
        });

        var ex = await Assert.ThrowsAsync<InternalNumberInUseException>(() =>
            products.CreateAsync(_session.CompanyId, new NewProduct
            {
                Name = "Special Sev", RetailPrice = 40m, InternalNumber = 3,
            }));

        Assert.Contains("already assigned to Local Farsan", ex.Message);
    }

    [Fact]
    public async Task ChangingAnInternalNumberFreesTheOldOne()
    {
        var products = _services.GetRequiredService<IProductService>();

        // Fill 1-4 so the freed 5 is genuinely the lowest gap afterwards.
        foreach (var n in new[] { 1, 2, 3, 4 })
        {
            await products.CreateAsync(_session.CompanyId, new NewProduct
            {
                Name = $"Filler {n}", RetailPrice = 10m, InternalNumber = n,
            });
        }

        var product = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Renumber Me", RetailPrice = 30m, InternalNumber = 5,
        });

        await products.UpdateAsync(product.Id, new NewProduct
        {
            Name = "Renumber Me", RetailPrice = 30m, InternalNumber = 20,
        }, isActive: true);

        var lookup = _services.GetRequiredService<IProductLookupService>();

        // 20 now finds it, and 5 finds nothing.
        var byNew = await lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "20");
        Assert.Equal(product.Id, byNew!.Id);

        var byOld = await lookup.FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, "5");
        Assert.Null(byOld);

        // And 5 is handed to the next product that needs a number.
        var next = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Takes The Freed Number", RetailPrice = 12m });
        Assert.Equal(5, next.InternalNumber);
    }

    [Fact]
    public async Task TypingAnInternalNumberAddsThatProductToTheBill()
    {
        var products = _services.GetRequiredService<IProductService>();
        var vm = CreateViewModel();

        await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Local Farsan", RetailPrice = 30m, InternalNumber = 3,
        });

        vm.ScanText = "3";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal("Local Farsan", line.Name);
        Assert.Equal(30m, line.UnitPrice);
    }

    [Fact]
    public async Task AManufacturerBarcodeIsKeptAsGiven()
    {
        var products = _services.GetRequiredService<IProductService>();

        var product = await products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Imported Wafers",
            RetailPrice = 90m,
            Barcode = "5012345678900",
        });

        await using var db = await Factory.CreateDbContextAsync();
        var code = await db.ProductBarcodes
            .Where(b => b.ProductId == product.Id).Select(b => b.Barcode).SingleAsync();

        Assert.Equal("5012345678900", code);
    }

    [Fact]
    public async Task TierPricesFallBackToRetailWhenLeftBlank()
    {
        var products = _services.GetRequiredService<IProductService>();
        var pricing = _services.GetRequiredService<IPricingService>();

        var product = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Hurried Entry", RetailPrice = 30m });

        // Billing at zero would be far worse than billing at retail.
        Assert.Equal(30m, pricing.GetUnitPrice(product, PriceTier.Wholesale));
        Assert.Equal(30m, pricing.GetUnitPrice(product, PriceTier.Feriwala));
    }

    [Theory]
    [InlineData("300 2", 300, 2, true)]
    [InlineData("300  2", 300, 2, true)]
    [InlineData("50.5 3", 50.5, 3, true)]
    [InlineData("100 0.5", 100, 0.5, true)]
    [InlineData("300", 0, 0, false)]
    [InlineData("300 ", 0, 0, false)]
    [InlineData(" 300 ", 0, 0, false)]
    [InlineData("300 0", 0, 0, false)]
    [InlineData("0 2", 0, 0, false)]
    [InlineData("Maggi 2", 0, 0, false)]
    [InlineData("300 2 1", 0, 0, false)]
    public void TryParseQuickSaleRecognizesSpaceSeparatedPriceAndQuantity(
        string input, decimal expectedPrice, decimal expectedQty, bool expectedResult)
    {
        var ok = BillingViewModel.TryParseQuickSale(input, out var price, out var qty);

        Assert.Equal(expectedResult, ok);
        if (expectedResult)
        {
            Assert.Equal(expectedPrice, price);
            Assert.Equal(expectedQty, qty);
        }
    }

    [Fact]
    public async Task SearchBoxQuickSaleShorthandAddsQuickSaleLine()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();
        vm.NewBillCommand.Execute(null);

        vm.ScanText = "300 2";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        Assert.Single(vm.ActiveTab!.Lines);
        var line = vm.ActiveTab.Lines[0];
        Assert.True(line.IsQuickSale);
        Assert.Equal(300m, line.UnitPrice);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(600m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task SearchBoxSingleNumberDoesNotAddQuickSale()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();
        vm.NewBillCommand.Execute(null);

        // "300" alone means no output / no quick sale
        vm.ScanText = "300";
        await vm.SubmitScanCommand.ExecuteAsync(null);

        Assert.Empty(vm.ActiveTab!.Lines);
    }
}


