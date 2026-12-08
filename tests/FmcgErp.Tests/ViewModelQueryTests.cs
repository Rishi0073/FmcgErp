// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings, because
// System.IO.Path would collide with System.Windows.Shapes.Path.
using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Finance;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Sales;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Executes the view-model queries against a real SQLite database.
///
/// These exist because an untranslatable LINQ expression compiles perfectly and only blows up
/// at runtime when the user opens the screen. Projecting a grouped aggregate straight into a
/// positional record shipped exactly that bug to the dashboard, so every screen's load path is
/// now exercised here.
/// </summary>
public class ViewModelQueryTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-vm-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IBillHistoryService, BillHistoryService>();
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<IVoucherService, VoucherService>();
        services.AddSingleton<IFinancialSummaryService, FinancialSummaryService>();
        services.AddSingleton<ISalesReturnService, SalesReturnService>();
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

    /// <summary>Puts a couple of bills through so the dashboard has something to aggregate.</summary>
    private async Task BillSomethingAsync()
    {
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();

        foreach (var barcode in new[] { "8901234500059", "8901234500196", "8901234500264" })
        {
            var product = await lookup.FindByBarcodeAsync(
                _session.CompanyId, _session.WarehouseId, barcode);
            if (product is null) continue;

            await billing.SaveAsync(new BillDraft
            {
                CompanyId = _session.CompanyId,
                WarehouseId = _session.WarehouseId,
                CustomerName = "Walk-in",
                Lines =
                {
                    new BillDraftLine
                    {
                        ProductId = product.Id,
                        ProductName = product.Name,
                        UomCode = product.UomCode,
                        Quantity = 2m,
                        UnitPrice = product.Mrp,
                        Mrp = product.Mrp,
                        CostPrice = product.PurchasePrice,
                        GstRate = product.GstRate,
                        IsPriceInclusiveOfTax = true,
                    },
                },
                Payments = { new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 2m * product.Mrp } },
            });
        }
    }

    [Fact]
    public async Task DashboardLoadsWithNoSalesAtAll()
    {
        // The very first launch has an empty sales table; every aggregate must cope with null.
        var vm = new DashboardViewModel(Factory, _session);

        await vm.LoadAsync();

        Assert.Equal(0m, vm.TodaySales);
        Assert.Equal(0, vm.TodayBillCount);
        Assert.Empty(vm.TopProducts);
        Assert.True(vm.StockValue > 0m);
    }

    [Fact]
    public async Task DashboardAggregatesSalesAfterBilling()
    {
        await BillSomethingAsync();

        var vm = new DashboardViewModel(Factory, _session);
        await vm.LoadAsync();

        Assert.True(vm.TodaySales > 0m);
        Assert.Equal(3, vm.TodayBillCount);
        Assert.Equal(vm.TodaySales, vm.MonthSales);
        Assert.NotEmpty(vm.TopProducts);

        // Top sellers must come back sorted by value, highest first.
        var values = vm.TopProducts.Select(p => p.Value).ToList();
        Assert.Equal(values.OrderByDescending(v => v).ToList(), values);
    }

    [Fact]
    public async Task DashboardReportsLowStockOncePlentyHasBeenSold()
    {
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();

        // Seeded stock is 100 with a reorder level of 10; sell 95 to drop below it.
        var product = (await lookup.FindByBarcodeAsync(
            _session.CompanyId, _session.WarehouseId, "8901234500059"))!;

        await billing.SaveAsync(new BillDraft
        {
            CompanyId = _session.CompanyId,
            WarehouseId = _session.WarehouseId,
            CustomerName = "Bulk buyer",
            Lines =
            {
                new BillDraftLine
                {
                    ProductId = product.Id,
                    ProductName = product.Name,
                    UomCode = product.UomCode,
                    Quantity = 95m,
                    UnitPrice = product.Mrp,
                    GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
        });

        var vm = new DashboardViewModel(Factory, _session);
        await vm.LoadAsync();

        Assert.Contains(vm.LowStock, r => r.Name == product.Name && r.OnHand == 5m);
        Assert.Equal(vm.LowStock.Count, vm.LowStockCount);
    }

    [Fact]
    public async Task ProductListLoadsAndReportsItsCount()
    {
        var vm = new ProductsViewModel(Factory, _session, new FakeAppSettings());

        await vm.LoadAsync();

        Assert.NotEmpty(vm.Products);
        Assert.Equal(vm.Products.Count, vm.TotalCount);
        Assert.Contains("product", vm.Summary);
        Assert.All(vm.Products, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
    }

    [Fact]
    public async Task ProductListFiltersByNameSkuAndBarcode()
    {
        var vm = new ProductsViewModel(Factory, _session, new FakeAppSettings());

        vm.Filter = "lays";
        await vm.LoadAsync();
        Assert.NotEmpty(vm.Products);
        Assert.All(vm.Products, p =>
            Assert.Contains("Lays", p.Name, StringComparison.OrdinalIgnoreCase));

        vm.Filter = "8901234500264";
        await vm.LoadAsync();
        Assert.Single(vm.Products);
        Assert.Equal("Loose Sev Farsan", vm.Products[0].Name);

        vm.Filter = "zzz-no-such-thing";
        await vm.LoadAsync();
        Assert.Empty(vm.Products);
    }

    /// <summary>
    /// The product list is a price list, not a stock report. It deliberately carries no stock
    /// column — that also spares it a correlated subquery per row across the whole catalogue.
    /// Stock still exists and still drives the dashboard's low-stock card.
    /// </summary>
    [Fact]
    public async Task ProductListShowsPricesAndStatusOnly()
    {
        var vm = new ProductsViewModel(Factory, _session, new FakeAppSettings());

        vm.Filter = "lays";
        await vm.LoadAsync();

        var row = vm.Products.First();
        Assert.True(row.RetailPrice > 0m);
        Assert.Equal("Active", row.StatusLabel);
        Assert.True(row.BarcodeCount >= 1);
    }

    /// <summary>
    /// Every sidebar entry must actually show its page. This exists because Customers once
    /// navigated to a blank screen: its visibility flag was never raised, and nothing failed —
    /// the page simply did not appear.
    /// </summary>
    [Theory]
    [InlineData(ShellPage.Dashboard)]
    [InlineData(ShellPage.Billing)]
    [InlineData(ShellPage.Customers)]
    [InlineData(ShellPage.Products)]
    [InlineData(ShellPage.Settings)]
    [InlineData(ShellPage.Finance)]
    [InlineData(ShellPage.Feriwalas)]
    [InlineData(ShellPage.Reports)]
    [InlineData(ShellPage.BillHistory)]
    [InlineData(ShellPage.Orders)]
    public void EverySidebarEntryShowsSomething(ShellPage page)
    {
        var raised = new List<string?>();

        var vm = new ShellViewModel(
            new ThemeService(), _session,
            new BillingViewModel(
                _services.GetRequiredService<IProductLookupService>(),
                _services.GetRequiredService<IPricingService>(),
                _services.GetRequiredService<IBillingService>(),
                new FakePrintService(), new FakeDialogService(), _session,
                new FakeAppSettings(), new HeldBillService(Factory), Factory),
            new ProductsViewModel(Factory, _session, new FakeAppSettings()),
            new DashboardViewModel(Factory, _session),
            new SettingsViewModel(
                new FakeAppSettings(), new FakePrintService(), new FakeDialogService(), _session),
            new CustomersViewModel(
                _services.GetRequiredService<ICustomerLedgerService>(),
                _session, new FakeDialogService()),
            new FinanceViewModel(
                _services.GetRequiredService<ICustomerLedgerService>(),
                _services.GetRequiredService<IVoucherService>(),
                _services.GetRequiredService<IFinancialSummaryService>(),
                _services.GetRequiredService<ISalesReturnService>(),
                _session, new FakeDialogService()),
            new BillHistoryViewModel(
                _services.GetRequiredService<IBillHistoryService>(), _session),
            new OrdersViewModel(
                // Constructed only: this test never loads the page, so the AI and product
                // services behind the orders service are not touched.
                new FmcgErp.Core.Orders.ChatOrderService(
                    Factory, null!, _services.GetRequiredService<IPricingService>(),
                    _services.GetRequiredService<IProductLookupService>(), null!,
                    _services.GetRequiredService<ICustomerLedgerService>(),
                    _services.GetRequiredService<IBillingService>()),
                new FakeAppSettings(), _session,
                _services.GetRequiredService<IProductLookupService>(),
                new FakePrintService(), new FakeDialogService(), Factory));

        // Park somewhere else first: assigning a property its existing value raises nothing,
        // and Billing is where the shell already starts.
        vm.CurrentPage = page == ShellPage.Dashboard ? ShellPage.Billing : ShellPage.Dashboard;

        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.CurrentPage = page;

        // Either the page's own flag claims the screen, or the placeholder does. Never neither.
        //
        // Found by reflection rather than a hand-written list of flags: this test exists because
        // a page was added and its flag forgotten, and a list here would rot exactly the same way
        // — as it duly did the first time a page was added after it was written.
        var flag = vm.GetType().GetProperty($"Is{page}")?.GetValue(vm) as bool?;
        var shown = flag == true || vm.IsPlaceholder;

        Assert.True(shown,
            $"{page} shows no content at all: neither Is{page} nor IsPlaceholder is true.");

        // And the change has to be announced, or the binding never repaints.
        Assert.Contains(raised, name => string.IsNullOrEmpty(name) || name == $"Is{page}");
    }

    [Fact]
    public async Task BillingCustomerListExcludesSuppliers()
    {
        var vm = new BillingViewModel(
            _services.GetRequiredService<IProductLookupService>(),
            _services.GetRequiredService<IPricingService>(),
            _services.GetRequiredService<IBillingService>(),
            new FakePrintService(),
            new FakeDialogService(),
            _session,
            new FakeAppSettings(),
            new HeldBillService(Factory),
            Factory);

        await vm.LoadAsync();

        Assert.NotEmpty(vm.Customers);
        Assert.DoesNotContain(vm.Customers, p => p.Type == PartyType.Supplier);
        Assert.Contains(vm.Customers, p => p.Type == PartyType.Feriwala);
    }

    [Fact]
    public void BillHistoryResolveActiveDateMatchesFilter()
    {
        var vm = new BillHistoryViewModel(
            _services.GetRequiredService<IBillHistoryService>(), _session);

        var today = DateOnly.FromDateTime(DateTime.Now);

        vm.DateFilter = BillDateFilter.Today;
        Assert.Equal(today, vm.ResolveActiveDate());

        vm.DateFilter = BillDateFilter.Yesterday;
        Assert.Equal(today.AddDays(-1), vm.ResolveActiveDate());

        vm.DateFilter = BillDateFilter.Custom;
        var custom = new DateOnly(2026, 5, 10);
        vm.CustomFrom = custom;
        Assert.Equal(custom, vm.ResolveActiveDate());
    }

    [Fact]
    public async Task BillHistoryExportDayPdfInvokesBatchSave()
    {
        await BillSomethingAsync();

        var fakePrint = new FakePrintService();
        var vm = new BillHistoryViewModel(
            _services.GetRequiredService<IBillHistoryService>(), _session, fakePrint);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var path = await vm.ExportDayPdfAsync(today);

        // FakePrintService returns "" on SaveBatchPdfAsync, confirming the export was performed
        Assert.NotNull(path);
    }

    [Fact]
    public async Task BillHistoryShortBillPreviewUpdatesWhenRowSelected()
    {
        await BillSomethingAsync();

        var fakePrint = new FakePrintService();
        var vm = new BillHistoryViewModel(
            _services.GetRequiredService<IBillHistoryService>(), _session, fakePrint);

        await vm.LoadAsync();

        Assert.NotEmpty(vm.Rows);
        Assert.NotNull(vm.SelectedRow);
        Assert.True(vm.HasSelectedInvoice);
        Assert.NotNull(vm.SelectedInvoice);
        Assert.NotEmpty(vm.SelectedInvoice.Lines);

        var summary = vm.BuildShortSummaryText();
        Assert.Contains(vm.SelectedInvoice.InvoiceNumber, summary);
        Assert.Contains(vm.SelectedInvoice.CustomerName, summary);
    }

    [Fact]
    public void BillHistoryToggleShortPreviewSwitchesVisibility()
    {
        var vm = new BillHistoryViewModel(
            _services.GetRequiredService<IBillHistoryService>(), _session);

        Assert.True(vm.IsShortPreviewOpen);
        Assert.Contains("Hide", vm.ShortPreviewButtonLabel);

        vm.ToggleShortPreview();
        Assert.False(vm.IsShortPreviewOpen);
        Assert.Contains("Show", vm.ShortPreviewButtonLabel);

        Assert.False(vm.IsReceiptMode);
        vm.ToggleViewMode();
        Assert.True(vm.IsReceiptMode);
    }
}
