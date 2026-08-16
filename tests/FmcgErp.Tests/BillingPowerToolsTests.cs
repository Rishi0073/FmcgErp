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
/// The counter's power tools: price editing, the tier hotkey, quantity shortcuts, customer and
/// price history, persistent held bills, repeat-bill and last-price.
///
/// The rule underneath all of them is that a completed bill is immutable — nothing here may
/// reach back and change what was already sold.
/// </summary>
public class BillingPowerToolsTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-power-{Guid.NewGuid():N}.db");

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
        services.AddSingleton<IHeldBillService, HeldBillService>();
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
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private IProductService Products => _services.GetRequiredService<IProductService>();
    private IProductLookupService Lookup => _services.GetRequiredService<IProductLookupService>();
    private ISalesHistoryService History => _services.GetRequiredService<ISalesHistoryService>();
    private IHeldBillService HeldBills => _services.GetRequiredService<IHeldBillService>();

    private BillingViewModel CreateViewModel() => new(
        Lookup,
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _session,
        new FakeAppSettings(),
        HeldBills,
        Factory);

    /// <summary>Lays 50g at 17 wholesale / 18 retail / 16 feriwala.</summary>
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

    // ═════════════════ 9. BASE PRICE EDITING ═════════════════

    [Fact]
    public async Task EditingAPriceRecalculatesTheLineAndTheBillAtOnce()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        Assert.Equal(180m, vm.ActiveTab!.Total);

        vm.ActiveTab.Lines[0].UnitPrice = 17m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(170m, vm.ActiveTab.Lines[0].LineTotal);
        Assert.Equal(170m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task ADecimalPriceIsAccepted()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].UnitPrice = 17.50m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(175m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task RemovingTheLastLineResetsTheBillTotal()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        vm.ActiveTab!.Lines.Remove(vm.ActiveTab.Lines[0]);

        Assert.Empty(vm.ActiveTab.Lines);
        Assert.Equal(0m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task ANegativePriceIsRejectedAndThePreviousOneKept()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        var line = vm.ActiveTab!.Lines[0];
        line.UnitPrice = 17m;

        line.UnitPrice = -5m;

        Assert.Equal(17m, line.UnitPrice);
        Assert.NotNull(line.PriceError);
    }

    [Fact]
    public async Task AZeroOrNegativeQuantityIsRejectedAndThePreviousOneKept()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        var line = vm.ActiveTab!.Lines[0];

        line.Quantity = 0m;
        Assert.Equal(10m, line.Quantity);

        line.Quantity = -3m;
        Assert.Equal(10m, line.Quantity);
        Assert.NotNull(line.PriceError);
    }

    [Fact]
    public async Task AnEditedPriceNeverReachesTheProductRecord()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].UnitPrice = 12m;

        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 120m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var product = await db.Products.FirstAsync(p => p.Id == lays.Id);

        Assert.Equal(17m, product.WholesalePrice);
        Assert.Equal(18m, product.RetailPrice);
        Assert.Equal(16m, product.FeriwalaPrice);

        // The next bill goes back to the customer's normal rate.
        var next = CreateViewModel();
        next.AddProduct(
            (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, lays.Id))!, 1m);
        Assert.Equal(18m, next.ActiveTab!.Lines[0].UnitPrice);
    }

    [Fact]
    public async Task AQuickSaleLinesPriceCanBeEditedToo()
    {
        var vm = CreateViewModel();

        vm.QuickSaleName = "Notebook";
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        vm.ActiveTab!.Lines[0].UnitPrice = 45m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(90m, vm.ActiveTab.Total);
    }

    // ═════════════════ 10. PRICE TIER HOTKEY ═════════════════

    [Fact]
    public async Task TheTierHotkeyCyclesTheSelectedLineThroughAllThreePrices()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        var line = vm.ActiveTab!.Lines[0];
        vm.ActiveTab.SelectedLine = line;

        line.PriceTier = PriceTier.Wholesale;
        line.UnitPrice = 17m;

        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);
        Assert.Equal(18m, line.UnitPrice);              // retail

        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);
        Assert.Equal(16m, line.UnitPrice);              // feriwala

        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);
        Assert.Equal(17m, line.UnitPrice);              // back to wholesale
    }

    [Fact]
    public async Task CyclingTiersOnlyMovesTheSelectedLine()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        var parle = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Parle-G", Barcode = "890222222222",
            WholesalePrice = 9m, RetailPrice = 10m, FeriwalaPrice = 8m,
        });

        vm.AddProduct(lays, 1m);
        vm.AddProduct(
            (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, parle.Id))!, 1m);

        vm.ActiveTab!.SelectedLine = vm.ActiveTab.Lines[0];
        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);

        // The other line is untouched at its retail rate.
        Assert.Equal(10m, vm.ActiveTab.Lines[1].UnitPrice);
    }

    [Fact]
    public async Task CyclingTiersNeverTouchesTheProductsSavedPrices()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        vm.ActiveTab!.SelectedLine = vm.ActiveTab.Lines[0];

        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);
        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);

        await using var db = await Factory.CreateDbContextAsync();
        var product = await db.Products.FirstAsync(p => p.Id == lays.Id);

        Assert.Equal(17m, product.WholesalePrice);
        Assert.Equal(18m, product.RetailPrice);
        Assert.Equal(16m, product.FeriwalaPrice);
    }

    // ═════════════════ 11. QUANTITY SHORTCUTS ═════════════════

    [Fact]
    public async Task QuickQuantityButtonsBumpTheSelectedLineWithoutAddingARow()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.SelectedLine = vm.ActiveTab.Lines[0];

        vm.BumpQuantity(10m);

        Assert.Single(vm.ActiveTab.Lines);
        Assert.Equal(20m, vm.ActiveTab.Lines[0].Quantity);
        Assert.Equal(360m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task TypingAQuantityRecalculatesImmediately()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].Quantity = 25m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(450m, vm.ActiveTab.Total);
    }

    // ═════════════════ 12. CUSTOMER HISTORY ═════════════════

    [Fact]
    public async Task CustomerHistoryShowsWhatTheyBoughtAndWhatTheyPaid()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 17m;

        vm.QuickSaleName = "Loose Farsan";
        vm.QuickSalePrice = "40";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 250m }]);

        var history = await History.GetCustomerPurchasesAsync(_session.CompanyId, customer.Id);

        Assert.Equal(2, history.Count);

        var catalogue = Assert.Single(history, h => h.ProductName == "Lays 50g");
        Assert.Equal(10m, catalogue.Quantity);
        Assert.Equal(17m, catalogue.UnitPrice);
        Assert.Equal(invoice!.InvoiceNumber, catalogue.InvoiceNumber);

        // Quick and Direct Sale lines count as history too — the customer was charged for them.
        Assert.Contains(history, h => h.ProductName == "Loose Farsan");
    }

    [Fact]
    public async Task ACustomerWithNoHistoryGetsAnEmptyList()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var customer = vm.Customers.First();
        Assert.Empty(await History.GetCustomerPurchasesAsync(_session.CompanyId, customer.Id));
    }

    // ═════════════════ 15. LAST SOLD PRICE ═════════════════

    [Fact]
    public async Task UseLastPriceAppliesThePreviousRateOnlyWhenAsked()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        // Sold once at a negotiated 17.
        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 17m;
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);

        // New bill for the same customer.
        vm.NewBillCommand.Execute(null);
        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 5m);
        vm.ActiveTab.SelectedLine = vm.ActiveTab.Lines[0];

        await vm.RefreshLastSoldPriceAsync(History);

        // The hint appears, but the rate on the bill has not moved by itself.
        Assert.True(vm.HasLastSoldHint);
        Assert.Equal(17m, vm.LastSoldPrice);
        Assert.Equal(17m, vm.ActiveTab.Lines[0].UnitPrice);

        // Push the rate up, then take the last price deliberately.
        vm.ActiveTab.Lines[0].UnitPrice = 18m;
        vm.UseLastPriceCommand.Execute(null);

        Assert.Equal(17m, vm.ActiveTab.Lines[0].UnitPrice);
        Assert.Equal(85m, vm.ActiveTab.Total);
    }

    [Fact]
    public async Task NoLastPriceIsShownForAProductTheCustomerHasNeverBought()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.ActiveTab!.Customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.AddProduct(lays, 1m);
        vm.ActiveTab.SelectedLine = vm.ActiveTab.Lines[0];

        await vm.RefreshLastSoldPriceAsync(History);

        Assert.False(vm.HasLastSoldHint);
        Assert.Null(vm.LastSoldPrice);
    }

    // ═════════════════ 16. PRICE HISTORY ═════════════════

    [Fact]
    public async Task PriceHistoryComesFromCompletedBillsOnly()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        // Two different customers, whatever bands the seed happens to give them — the point is
        // that the same product shows both rates it was actually sold at.
        var wholesale = vm.Customers[0];
        var retail = vm.Customers[1];

        vm.ActiveTab!.Customer = wholesale;
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 17m;
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);

        vm.NewBillCommand.Execute(null);
        vm.ActiveTab!.Customer = retail;
        vm.AddProduct(lays, 5m);
        vm.ActiveTab.Lines[0].UnitPrice = 18m;
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 90m }]);

        var history = await History.GetPriceHistoryAsync(_session.CompanyId, lays.Id);

        Assert.Equal(2, history.Count);
        Assert.Contains(history, h => h.UnitPrice == 17m && h.CustomerName == wholesale.Name);
        Assert.Contains(history, h => h.UnitPrice == 18m && h.CustomerName == retail.Name);
    }

    [Fact]
    public async Task RepricingAProductDoesNotRewritePastSales()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].UnitPrice = 17m;
        await vm.CheckoutAsync([new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);

        // The owner puts the price up afterwards.
        await Products.UpdateAsync(lays.Id, new NewProduct
        {
            Name = "Lays 50g", WholesalePrice = 25m, RetailPrice = 26m, FeriwalaPrice = 24m,
        }, isActive: true);

        var history = await History.GetPriceHistoryAsync(_session.CompanyId, lays.Id);

        // The bill still says what was actually charged that day.
        Assert.Equal(17m, Assert.Single(history).UnitPrice);
    }

    [Fact]
    public async Task RenamingAProductDoesNotRewritePastSales()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 1m);
        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 18m }]);

        await Products.UpdateAsync(lays.Id, new NewProduct
        {
            Name = "Lays Classic 50g", WholesalePrice = 17m, RetailPrice = 18m, FeriwalaPrice = 16m,
        }, isActive: true);

        await using var db = await Factory.CreateDbContextAsync();
        var line = await db.SalesInvoiceLines.FirstAsync(l => l.SalesInvoiceId == invoice!.Id);

        Assert.Equal("Lays 50g", line.ProductName);
        Assert.Equal(18m, line.UnitPrice);
    }

    // ═════════════════ 13. HELD BILLS ═════════════════

    [Fact]
    public async Task AHeldBillSurvivesTheApplicationClosing()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 3m);
        vm.ActiveTab.Lines[0].UnitPrice = 16.5m;

        vm.QuickSaleName = "Notebook";
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        await vm.HoldBillCommand.ExecuteAsync(null);

        // A brand-new view-model, as the next launch would build.
        var reopened = CreateViewModel();
        await reopened.LoadAsync();

        var restored = Assert.Single(reopened.HeldBills);
        Assert.Equal(customer.Id, restored.Customer!.Id);
        Assert.Equal(2, restored.Lines.Count);

        var catalogue = Assert.Single(restored.Lines, l => l.ProductId == lays.Id);
        Assert.Equal(3m, catalogue.Quantity);
        Assert.Equal(16.5m, catalogue.UnitPrice);      // the negotiated rate came back too

        var quick = Assert.Single(restored.Lines, l => l.ProductId is null);
        Assert.Equal("Notebook", quick.Name);
        Assert.Equal(50m, quick.UnitPrice);
        Assert.Equal(2m, quick.Quantity);
    }

    [Fact]
    public async Task TwoHeldBillsStaySeparate()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();

        vm.AddProduct(lays, 5m);
        await vm.HoldBillCommand.ExecuteAsync(null);

        vm.AddProduct(lays, 9m);
        await vm.HoldBillCommand.ExecuteAsync(null);

        var parked = await HeldBills.GetHeldAsync(_session.CompanyId);

        Assert.Equal(2, parked.Count);
        Assert.Equal(2, parked.Select(p => p.SessionId).Distinct().Count());
        Assert.Contains(parked, p => p.Total == 90m);    // 5 × 18
        Assert.Contains(parked, p => p.Total == 162m);   // 9 × 18
    }

    [Fact]
    public async Task ResumingAHeldBillClearsItsParkedCopy()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 5m);
        await vm.HoldBillCommand.ExecuteAsync(null);

        var held = Assert.Single(vm.HeldBills);
        vm.ResumeBillCommand.Execute(held);

        // Give the background release a moment, then confirm nothing is left parked.
        await Task.Delay(200);
        Assert.Empty(await HeldBills.GetHeldAsync(_session.CompanyId));

        Assert.False(held.IsHeld);
        Assert.Equal(5m, held.Lines[0].Quantity);
    }

    [Fact]
    public async Task DeletingAHeldBillRemovesItEverywhere()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 5m);
        await vm.HoldBillCommand.ExecuteAsync(null);

        var held = Assert.Single(vm.HeldBills);
        await vm.DeleteHeldBillAsync(held);

        Assert.Empty(vm.HeldBills);
        Assert.Empty(await HeldBills.GetHeldAsync(_session.CompanyId));
    }

    [Fact]
    public async Task AHeldBillIsNotASale()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 5m);
        await vm.HoldBillCommand.ExecuteAsync(null);

        await using var db = await Factory.CreateDbContextAsync();

        // Nothing was invoiced, nothing was taken off the shelf.
        Assert.Equal(0, await db.SalesInvoices.CountAsync());
        Assert.Equal(1, await db.HeldBills.CountAsync());
    }

    // ═════════════════ 14. REPEAT A BILL ═════════════════

    [Fact]
    public async Task RepeatingABillLeavesTheOriginalAloneAndTakesANewNumber()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 15m;              // a one-off rate that day

        var original = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 150m }]);

        await vm.RepeatBillAsync(History, original!.Id, customer);

        // Same product and quantity, but today's rate rather than the old one-off.
        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal(lays.Id, line.ProductId);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(17m, line.UnitPrice);

        var repeated = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 170m }]);

        Assert.NotEqual(original.InvoiceNumber, repeated!.InvoiceNumber);

        // The original is exactly as it was left.
        await using var db = await Factory.CreateDbContextAsync();
        var untouched = await db.SalesInvoices
            .Include(i => i.Lines)
            .FirstAsync(i => i.Id == original.Id);

        Assert.Equal(150m, untouched.GrandTotal);
        Assert.Equal(15m, untouched.Lines[0].UnitPrice);
    }

    [Fact]
    public async Task RepeatingABillCopiesQuickSaleLinesAtTheirOriginalRate()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        vm.QuickSaleName = "Notebook";
        vm.QuickSalePrice = "50";
        vm.QuickSaleQuantity = "2";
        vm.AddQuickSale();

        var original = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 100m }]);

        await vm.RepeatBillAsync(History, original!.Id, null);

        // There is no catalogue price to look up, so the old rate is the only sensible one.
        var line = Assert.Single(vm.ActiveTab!.Lines);
        Assert.Equal("Notebook", line.Name);
        Assert.Equal(50m, line.UnitPrice);
        Assert.Equal(2m, line.Quantity);
    }

    [Fact]
    public async Task ARepeatedBillCanStillBeEditedBeforeItIsSaved()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        vm.AddProduct(lays, 10m);
        var original = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 180m }]);

        await vm.RepeatBillAsync(History, original!.Id, null);

        vm.ActiveTab!.Lines[0].Quantity = 4m;
        vm.ActiveTab.Lines[0].UnitPrice = 20m;
        vm.ActiveTab.Recalculate();

        Assert.Equal(80m, vm.ActiveTab.Total);
    }

    // ═════════════════ PRIVACY ═════════════════

    [Fact]
    public async Task NothingFromTheseToolsLeaksOntoThePrintedBill()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        await vm.RepriceActiveTabAsync();
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.SelectedLine = vm.ActiveTab.Lines[0];

        await vm.CycleLinePriceTierCommand.ExecuteAsync(null);

        var saved = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 180m }]);

        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices
            .Include(i => i.Lines).Include(i => i.Payments)
            .FirstAsync(i => i.Id == saved!.Id);

        var company = new Company { Name = "Abirami Biscuit Stall", City = "Thuckalay" };
        var text = ThermalReceiptBuilder.Preview(company, invoice, ThermalPaper.Mm80, null);

        foreach (var forbidden in new[]
                 {
                     "Wholesale", "Retail", "Feriwala",
                     "Customer Type", "Price Level", "Price Category", "Tier",
                 })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}

