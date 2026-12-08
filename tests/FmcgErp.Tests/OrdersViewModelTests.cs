using System.IO;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Orders;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

public class OrdersViewModelTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private FakeDialogService _dialogs = null!;

    private sealed class SilentChat : IOrderChatService
    {
        public Task<OrderAnalysis> AnalyseAsync(AiEndpoint endpoint, string message,
            IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default) =>
            Task.FromResult(new OrderAnalysis(Array.Empty<OrderLineDraft>(), null, null));
    }

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-vmtests-{Guid.NewGuid():N}.db");
        _dialogs = new FakeDialogService();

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
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IOrderChatService, SilentChat>();
        services.AddSingleton<IChatOrderService, ChatOrderService>();
        services.AddSingleton<IAppSettings, FakeAppSettings>();
        services.AddSingleton<IPrintService, FakePrintService>();
        services.AddSingleton<IDialogService>(_dialogs);
        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<OrdersViewModel>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

        await using var db = await Factory.CreateDbContextAsync();
        ((SessionService)_services.GetRequiredService<ISessionService>()).SignIn(
            await db.Users.FirstAsync(), await db.Companies.FirstAsync(), await db.Warehouses.FirstAsync());
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    [Fact]
    public async Task ImportMultiOrderBatchCreatesTwentyOrdersAndSelectsFirst()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();

        var sb = new System.Text.StringBuilder();
        for (int i = 1; i <= 20; i++)
        {
            sb.AppendLine($"{i}. Shop {i} - 98200112{i:D2}");
            sb.AppendLine($"Item A {i} pkts");
            sb.AppendLine($"Item B {i + 1} pkts");
            sb.AppendLine();
        }

        var count = await vm.ImportMultiOrderBatchAsync(sb.ToString(), autoProcessWithAi: false);

        Assert.Equal(20, count);
        Assert.Equal(20, vm.TotalCount);
        Assert.Equal(20, vm.Rows.Count);
        Assert.True(vm.HasEditor);
        Assert.Equal("Shop 1", vm.EditCustomerName);
        Assert.Equal("9820011201", vm.EditCustomerPhone);
    }

    [Fact]
    public async Task MultiShopDetectedInEditTextAndCanSplitCurrentOrder()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();

        // Create an initial draft order
        await vm.NewOrderCommand.ExecuteAsync(null);
        Assert.True(vm.HasEditor);
        Assert.False(vm.HasMultiShopInEdit);

        var multiShopText =
            "1. Krishna Store - 9820011201\nParle-G 10\n\n" +
            "2. Balaji Traders - 9820011202\nGood Day 20\n\n" +
            "3. Murugan Kirana - 9820011203\nFrooti 5\n";

        vm.EditText = multiShopText;

        Assert.True(vm.HasMultiShopInEdit);
        Assert.Equal(3, vm.MultiShopCountInEdit);
        Assert.Contains("Krishna Store", vm.MultiShopHintText);

        // Split current order
        await vm.SplitCurrentOrderCommand.ExecuteAsync(null);

        // Order 1 was updated with Krishna Store
        Assert.Equal("Krishna Store", vm.EditCustomerName);
        Assert.Equal("9820011201", vm.EditCustomerPhone);
        Assert.Contains("Parle-G 10", vm.EditText);
        Assert.False(vm.HasMultiShopInEdit); // Now it only contains 1 shop

        // In total, 3 orders exist
        Assert.Equal(3, vm.TotalCount);
    }

    [Fact]
    public async Task LineToggleModeSwitchesBetweenProductAndMessageName()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();
        await vm.NewOrderCommand.ExecuteAsync(null);

        // Add a line
        await vm.AddLineCommand.ExecuteAsync(null);
        var line = Assert.Single(vm.Lines);

        // Initially without a ProductId, it's in UseMessageName mode
        Assert.True(line.UseMessageName);
        Assert.Equal("Use a product", line.ToggleLabel);

        // Switch to product mode
        line.ToggleModeCommand.Execute(null);
        Assert.False(line.UseMessageName);
        Assert.Equal("Use message name", line.ToggleLabel);

        // Switch back to message name mode
        line.SourceText = "Gold Winner 1L";
        line.ToggleModeCommand.Execute(null);
        Assert.True(line.UseMessageName);
        Assert.Equal("Gold Winner 1L", line.Name);
        Assert.Equal("Use a product", line.ToggleLabel);
    }

    [Fact]
    public async Task UseOriginalTextResetsNameToSourceText()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();
        await vm.NewOrderCommand.ExecuteAsync(null);
        await vm.AddLineCommand.ExecuteAsync(null);
        var line = Assert.Single(vm.Lines);

        line.SourceText = "Britannia 50-50 200g";
        line.Name = "Random Edited Name";

        line.UseOriginalTextCommand.Execute(null);
        Assert.Equal("Britannia 50-50 200g", line.Name);
    }

    [Fact]
    public async Task SaveLineAsProductCreatesProductInCatalogAndLinksLine()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();
        await vm.NewOrderCommand.ExecuteAsync(null);
        await vm.AddLineCommand.ExecuteAsync(null);
        var line = Assert.Single(vm.Lines);

        line.Name = "Special Masala Chai 250g";
        line.PriceText = "145.00";
        line.QuantityText = "3";
        line.UseMessageName = true;

        Assert.True(line.CanSaveAsProduct);

        // Save as product
        await vm.SaveLineAsProductCommand.ExecuteAsync(line);

        // Verify product was created and assigned
        Assert.False(line.UseMessageName);
        Assert.True(line.ProductChoice > 0);

        var productService = _services.GetRequiredService<IProductService>();
        var product = await productService.GetAsync(line.ProductChoice);
        Assert.NotNull(product);
        Assert.Equal("Special Masala Chai 250g", product.Name);
        Assert.Equal(145.00m, product.RetailPrice);
    }

    [Fact]
    public async Task PrintConfirmedOrderRemovesItFromOrdersQueue()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();
        await vm.NewOrderCommand.ExecuteAsync(null);
        await vm.AddLineCommand.ExecuteAsync(null);

        var line = Assert.Single(vm.Lines);
        line.Name = "Soap 100g";
        line.QuantityText = "2";
        line.PriceText = "35";
        line.UseMessageName = true;

        // Save order and check status
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.CanConfirm);

        // Confirm into a real bill
        _dialogs.ConfirmAnswer = true; // confirm dialog
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmed);
        var orderId = vm.EditId!.Value;
        var invoiceNumber = vm.EditInvoiceNumber;
        Assert.False(string.IsNullOrWhiteSpace(invoiceNumber));

        // Print this bill
        await vm.PrintCurrentCommand.ExecuteAsync(null);

        // Order should now be removed from the orders queue
        Assert.False(vm.HasEditor);
        Assert.Empty(vm.Rows);
        Assert.Equal(0, vm.TotalCount);

        // ChatOrder should be deleted from DB
        var chatOrderService = _services.GetRequiredService<IChatOrderService>();
        Assert.Null(await chatOrderService.GetAsync(1, orderId));

        // But the real SalesInvoice MUST remain in DB!
        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices.FirstOrDefaultAsync(i => i.InvoiceNumber == invoiceNumber);
        Assert.NotNull(invoice);
    }

    [Fact]
    public async Task BatchPrintSelectedConfirmedOrdersRemovesThemFromOrdersQueue()
    {
        var vm = _services.GetRequiredService<OrdersViewModel>();
        await vm.LoadAsync();

        // Create Order 1
        await vm.NewOrderCommand.ExecuteAsync(null);
        await vm.AddLineCommand.ExecuteAsync(null);
        var l1 = Assert.Single(vm.Lines);
        l1.Name = "Item 1";
        l1.QuantityText = "1";
        l1.PriceText = "50";
        l1.UseMessageName = true;
        await vm.SaveCommand.ExecuteAsync(null);
        _dialogs.ConfirmAnswer = true;
        await vm.ConfirmCommand.ExecuteAsync(null);
        var o1Id = vm.EditId!.Value;
        var o1Invoice = vm.EditInvoiceNumber;

        // Create Order 2
        await vm.NewOrderCommand.ExecuteAsync(null);
        await vm.AddLineCommand.ExecuteAsync(null);
        var l2 = Assert.Single(vm.Lines);
        l2.Name = "Item 2";
        l2.QuantityText = "2";
        l2.PriceText = "25";
        l2.UseMessageName = true;
        await vm.SaveCommand.ExecuteAsync(null);
        _dialogs.ConfirmAnswer = true;
        await vm.ConfirmCommand.ExecuteAsync(null);
        var o2Id = vm.EditId!.Value;
        var o2Invoice = vm.EditInvoiceNumber;

        // Select all confirmed orders
        await vm.SelectConfirmedCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.SelectedCount);

        // Batch print selected
        await vm.PrintSelectedCommand.ExecuteAsync(null);

        // Both orders should be removed from the queue
        Assert.Equal(0, vm.TotalCount);
        Assert.Empty(vm.Rows);
        Assert.Equal(0, vm.SelectedCount);

        // ChatOrders deleted, SalesInvoices preserved
        var chatOrderService = _services.GetRequiredService<IChatOrderService>();
        Assert.Null(await chatOrderService.GetAsync(1, o1Id));
        Assert.Null(await chatOrderService.GetAsync(1, o2Id));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.NotNull(await db.SalesInvoices.FirstOrDefaultAsync(i => i.InvoiceNumber == o1Invoice));
        Assert.NotNull(await db.SalesInvoices.FirstOrDefaultAsync(i => i.InvoiceNumber == o2Invoice));
    }
}

