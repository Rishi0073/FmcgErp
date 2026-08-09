// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings, because
// System.IO.Path would collide with System.Windows.Shapes.Path.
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
/// Covers the billing screen's behaviour without a UI: the quantity prompt is behind an
/// interface, so picking a product can be driven from a test the same way a cashier drives it.
/// </summary>
public class PosViewModelTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private FakeQuantityPrompt _prompt = null!;
    private FakeSession _session = null!;

    private const string LaysBarcode = "8901234500059";  // MRP 20, GST 5%
    private const string FarsanBarcode = "8901234500264"; // loose sev, 260/kg

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-pos-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var warehouse = await db.Warehouses.FirstAsync();

        _prompt = new FakeQuantityPrompt();
        _session = new FakeSession(company, warehouse);
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private PosViewModel CreateViewModel() => new(
        _services.GetRequiredService<IProductLookupService>(),
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _prompt,
        _session,
        Factory);

    private async Task<ProductLookup> ProductAsync(string barcode) =>
        (await _services.GetRequiredService<IProductLookupService>()
            .FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, barcode))!;

    [Fact]
    public async Task PickingAProductAsksForQuantityBeforeAdding()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        _prompt.Reply = new QuantityPromptResult(true, Quantity: 4m, UnitPrice: 20m);
        vm.AddProductWithPrompt(product);

        Assert.Equal(1, _prompt.CallCount);
        Assert.Same(product, _prompt.LastProduct);

        var line = Assert.Single(vm.Lines);
        Assert.Equal(4m, line.Quantity);
        Assert.Equal(80m, vm.GrandTotal);
    }

    [Fact]
    public async Task CancellingThePromptAddsNothing()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        _prompt.Reply = new QuantityPromptResult(false, 0m, 0m);
        vm.AddProductWithPrompt(product);

        Assert.Empty(vm.Lines);
        Assert.Equal(0m, vm.GrandTotal);
    }

    [Fact]
    public async Task ThePromptCanOverrideTheRateForThatLineOnly()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        // Cashier knocks the rate down to 18 for this customer.
        _prompt.Reply = new QuantityPromptResult(true, 2m, 18m);
        vm.AddProductWithPrompt(product);

        var line = Assert.Single(vm.Lines);
        Assert.Equal(18m, line.UnitPrice);
        Assert.Equal(36m, vm.GrandTotal);
    }

    [Fact]
    public async Task ThePromptOpensWithTheTierPriceAlreadyFilledIn()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        vm.PriceTier = PriceTier.Wholesale;
        _prompt.Reply = new QuantityPromptResult(false, 0m, 0m);
        vm.AddProductWithPrompt(product);

        // Seeded wholesale price for this line is 17.00, not the 20.00 MRP.
        Assert.Equal(17m, _prompt.LastSuggestedPrice);
    }

    [Fact]
    public async Task LooseGoodsAcceptAFractionalWeightFromThePrompt()
    {
        var vm = CreateViewModel();
        var sev = await ProductAsync(FarsanBarcode);

        Assert.True(sev.IsWeighed);

        _prompt.Reply = new QuantityPromptResult(true, 0.25m, 260m);
        vm.AddProductWithPrompt(sev);

        var line = Assert.Single(vm.Lines);
        Assert.Equal(0.25m, line.Quantity);
        Assert.Equal(65m, vm.GrandTotal);
    }

    [Fact]
    public async Task AddingTheSameItemTwiceMergesIntoOneLine()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        _prompt.Reply = new QuantityPromptResult(true, 2m, 20m);
        vm.AddProductWithPrompt(product);
        vm.AddProductWithPrompt(product);

        var line = Assert.Single(vm.Lines);
        Assert.Equal(4m, line.Quantity);
    }

    [Fact]
    public async Task WithGstOffTheScreenTotalsCarryNoTax()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        Assert.False(vm.IsGstEnabled);

        _prompt.Reply = new QuantityPromptResult(true, 3m, 20m);
        vm.AddProductWithPrompt(product);

        Assert.Equal(0m, vm.CgstTotal);
        Assert.Equal(0m, vm.SgstTotal);
        Assert.Equal(0m, vm.IgstTotal);
        Assert.Equal(60m, vm.TaxableTotal);
        Assert.Equal(60m, vm.GrandTotal);
    }

    [Fact]
    public async Task WithGstOnTheSameBillSplitsOutCgstAndSgst()
    {
        _session.GstEnabled = true;

        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        _prompt.Reply = new QuantityPromptResult(true, 3m, 20m);
        vm.AddProductWithPrompt(product);

        Assert.Equal(1.43m, vm.CgstTotal);
        Assert.Equal(1.43m, vm.SgstTotal);
        Assert.Equal(57.14m, vm.TaxableTotal);
        Assert.Equal(60m, vm.GrandTotal);
    }

    [Fact]
    public async Task RemovingTheSelectedLineClearsTheBill()
    {
        var vm = CreateViewModel();
        var product = await ProductAsync(LaysBarcode);

        _prompt.Reply = new QuantityPromptResult(true, 1m, 20m);
        vm.AddProductWithPrompt(product);

        vm.SelectedLine = vm.Lines[0];
        vm.RemoveSelectedLineCommand.Execute(null);

        Assert.Empty(vm.Lines);
        Assert.Equal(0m, vm.GrandTotal);
    }

    // ---- fakes -------------------------------------------------------------

    private sealed class FakeQuantityPrompt : IQuantityPrompt
    {
        public QuantityPromptResult Reply { get; set; } = new(true, 1m, 0m);
        public int CallCount { get; private set; }
        public ProductLookup? LastProduct { get; private set; }
        public decimal LastSuggestedPrice { get; private set; }

        public QuantityPromptResult Ask(
            ProductLookup product, decimal suggestedPrice, decimal initialQuantity = 1m)
        {
            CallCount++;
            LastProduct = product;
            LastSuggestedPrice = suggestedPrice;
            return Reply;
        }
    }

    private sealed class FakeSession : ISessionService
    {
        public FakeSession(Company company, Warehouse warehouse)
        {
            Company = company;
            Warehouse = warehouse;
            User = new User { Id = 1, FullName = "Test", Role = UserRole.Owner };
        }

        public User? User { get; private set; }
        public Company? Company { get; private set; }
        public Warehouse? Warehouse { get; private set; }

        public bool GstEnabled { get; set; }

        public int CompanyId => Company!.Id;
        public int WarehouseId => Warehouse!.Id;
        public bool IsSignedIn => true;
        public bool IsGstEnabled => GstEnabled;

        public void SignIn(User user, Company company, Warehouse warehouse) { }
        public void SignOut() { }
        public bool Can(UserRole minimumRole) => true;
    }

    private sealed class FakeDialogService : IDialogService
    {
        public void Info(string message, string title = "") { }
        public void Warn(string message, string title = "") { }
        public void Error(string message, string title = "") { }
        public bool Confirm(string message, string title = "") => true;
    }

    private sealed class FakePrintService : IPrintService
    {
        public Task<bool> PrintThermalAsync(Company c, SalesInvoice i, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<string> SavePdfAsync(Company c, SalesInvoice i, CancellationToken ct = default)
            => Task.FromResult("");

        public Task<string?> GetSettingAsync(int companyId, string key, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task SetSettingAsync(int companyId, string key, string? value, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
