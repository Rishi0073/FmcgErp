using System.IO;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Orders;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Domain;
using FmcgErp.Printing;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// The multi-order workflow against a real SQLite file and the real billing service: orders stay
/// independent, a confirmed order is a real cash-paid invoice, and nothing can bill twice.
/// </summary>
public class ChatOrderServiceTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private FakeOrderChat _ai = null!;
    private int _companyId;
    private int _warehouseId;
    private IReadOnlyList<ProductLookup> _catalog = Array.Empty<ProductLookup>();

    private sealed class FakeOrderChat : IOrderChatService
    {
        public Func<string, OrderAnalysis>? Reply { get; set; }
        public int Calls { get; private set; }

        public Task<OrderAnalysis> AnalyseAsync(AiEndpoint endpoint, string message,
            IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Reply!(message));
        }
    }

    private sealed class ThrowingOrderChat : IOrderChatService
    {
        public Task<OrderAnalysis> AnalyseAsync(AiEndpoint endpoint, string message,
            IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default) =>
            throw new AiException("The AI service took too long to answer. Try again.");
    }

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-orders-{Guid.NewGuid():N}.db");
        _ai = new FakeOrderChat();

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
        services.AddSingleton<IOrderChatService>(_ai);
        services.AddSingleton<IChatOrderService, ChatOrderService>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

        await using var db = await Factory.CreateDbContextAsync();
        _companyId = (await db.Companies.FirstAsync()).Id;
        _warehouseId = (await db.Warehouses.FirstAsync()).Id;
        _catalog = await _services.GetRequiredService<IProductLookupService>()
            .BrowseAsync(_companyId, _warehouseId, false, null, null, 400);
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private IChatOrderService Orders => _services.GetRequiredService<IChatOrderService>();

    private static readonly AiEndpoint Endpoint = new("https://example.invalid/v1", "key", "model");

    private ConfirmOptions Confirm(bool saveNew = false) => new(_warehouseId, null, "en", saveNew);

    private static ChatOrderEdit EditOf(ChatOrder o, string? name, string? phone,
        params ChatOrderLineEdit[] lines) =>
        new(o.Id, o.Version, o.OriginalText, name, phone, lines);

    private ChatOrderLineEdit ProductLine(int index, decimal qty, decimal price) =>
        new(_catalog[index].Id, _catalog[index].Name, qty, price, _catalog[index].Name, false);

    /// <summary>An order whose lines are all complete, ready to confirm without the AI.</summary>
    private async Task<ChatOrder> ReadyOrderAsync(string text = "shop order", string customer = "Shree Gajanan Store",
        string? phone = "9821444212")
    {
        var order = await Orders.CreateAsync(_companyId, null, text);
        return await Orders.SaveAsync(_companyId,
            EditOf(order, customer, phone, ProductLine(0, 2m, 20m), ProductLine(1, 3m, 15m)));
    }

    [Fact]
    public async Task EveryOrderGetsItsOwnIdNumberAndStaysDraft()
    {
        var a = await Orders.CreateAsync(_companyId, null, "first");
        var b = await Orders.CreateAsync(_companyId, null, "second");

        Assert.NotEqual(a.Id, b.Id);
        Assert.NotEqual(a.OrderGuid, b.OrderGuid);
        Assert.Equal(a.Number + 1, b.Number);
        Assert.Equal(ChatOrderStatus.Draft, a.Status);
    }

    [Fact]
    public async Task EditingOneOrderNeverTouchesAnother()
    {
        var a = await ReadyOrderAsync("order A", "Customer A", null);
        var b = await ReadyOrderAsync("order B", "Customer B", null);

        await Orders.SaveAsync(_companyId, EditOf(a, "Customer A edited", null, ProductLine(2, 9m, 11m)));

        var reloadedB = (await Orders.GetAsync(_companyId, b.Id))!;
        Assert.Equal("order B", reloadedB.OriginalText);
        Assert.Equal("Customer B", reloadedB.CustomerName);
        Assert.Equal(2, reloadedB.Lines.Count);
        Assert.Equal(b.Version, reloadedB.Version);
    }

    [Fact]
    public async Task AStaleEditIsRejectedInsteadOfOverwriting()
    {
        var order = await ReadyOrderAsync();
        var stale = EditOf(order, "Old view", null, ProductLine(0, 1m, 5m));

        await Orders.SaveAsync(_companyId, EditOf(order, "Newer save", null, ProductLine(0, 1m, 5m)));

        await Assert.ThrowsAsync<ChatOrderConflictException>(() => Orders.SaveAsync(_companyId, stale));
        Assert.Equal("Newer save", (await Orders.GetAsync(_companyId, order.Id))!.CustomerName);
    }

    [Fact]
    public async Task ProcessingReadsTheMessageAndFlagsWhatNeedsAPrice()
    {
        _ai.Reply = _ => new OrderAnalysis(new[]
        {
            new OrderLineDraft("Lays 2", 2m, _catalog[0].Id, Array.Empty<int>(), 0.95, "Lays"),
            new OrderLineDraft("leavit 3", 3m, null, Array.Empty<int>(), 0.2, "leavit"),
        }, "Shree Gajanan store", "9821444212");

        var order = await Orders.CreateAsync(_companyId, null, "Shree Gajanan store\nLays 2\nleavit 3");
        var processed = await Orders.ProcessAsync(_companyId, order.Id, Endpoint, _catalog);

        Assert.Equal(ChatOrderStatus.NeedsReview, processed.Status);
        Assert.Equal("Shree Gajanan store", processed.CustomerName);
        Assert.Equal("9821444212", processed.CustomerPhone);
        Assert.Equal(2, processed.Lines.Count);
        Assert.True(processed.Lines[0].UnitPrice > 0m);          // priced from the catalogue
        Assert.Null(processed.Lines[1].ProductId);               // "leavit" is not a product
        Assert.Equal("Leavit", processed.Lines[1].Name);
        Assert.Equal(0m, processed.Lines[1].UnitPrice);
        Assert.Contains("1 item", processed.StatusMessage);
    }

    [Fact]
    public async Task AFailedReadKeepsTheTextAndCanBeRetried()
    {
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
        services.AddSingleton<IOrderChatService, ThrowingOrderChat>();
        services.AddSingleton<IChatOrderService, ChatOrderService>();
        await using var failing = services.BuildServiceProvider();
        var failingOrders = failing.GetRequiredService<IChatOrderService>();

        var order = await failingOrders.CreateAsync(_companyId, null, "keep this text");
        var result = await failingOrders.ProcessAsync(_companyId, order.Id, Endpoint, _catalog);

        Assert.Equal(ChatOrderStatus.Failed, result.Status);
        Assert.Contains("too long", result.StatusMessage);
        Assert.Equal("keep this text", result.OriginalText);

        // Retry with a working AI.
        _ai.Reply = _ => new OrderAnalysis(new[]
        {
            new OrderLineDraft("x", 1m, _catalog[0].Id, Array.Empty<int>(), 0.9, "x"),
        }, null, null);
        var retried = await Orders.ProcessAsync(_companyId, order.Id, Endpoint, _catalog);
        Assert.Equal(ChatOrderStatus.ReadyToConfirm, retried.Status);
    }

    [Fact]
    public async Task ReprocessingReplacesLinesButKeepsTheOriginalText()
    {
        _ai.Reply = _ => new OrderAnalysis(new[]
        {
            new OrderLineDraft("a", 1m, _catalog[0].Id, Array.Empty<int>(), 0.9, "a"),
            new OrderLineDraft("b", 1m, _catalog[1].Id, Array.Empty<int>(), 0.9, "b"),
        }, null, null);

        var order = await Orders.CreateAsync(_companyId, null, "original message");
        await Orders.ProcessAsync(_companyId, order.Id, Endpoint, _catalog);
        var again = await Orders.ProcessAsync(_companyId, order.Id, Endpoint, _catalog);

        Assert.Equal("original message", again.OriginalText);
        Assert.Equal(2, again.Lines.Count);          // replaced, not doubled
    }

    [Fact]
    public async Task ConfirmingMakesARealInvoicePaidInFullInCash()
    {
        var order = await ReadyOrderAsync();
        Assert.Equal(ChatOrderStatus.ReadyToConfirm, order.Status);

        var confirmed = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        Assert.Equal(ChatOrderStatus.Confirmed, confirmed.Status);
        Assert.NotNull(confirmed.SalesInvoiceId);
        Assert.False(string.IsNullOrWhiteSpace(confirmed.InvoiceNumber));
        Assert.NotNull(confirmed.CustomerId);                    // the new customer was added

        await using var db = await Factory.CreateDbContextAsync();
        var invoice = await db.SalesInvoices.Include(i => i.Lines).Include(i => i.Payments)
            .SingleAsync(i => i.Id == confirmed.SalesInvoiceId);

        Assert.Equal(2, invoice.Lines.Count);
        Assert.Equal(0m, invoice.BalanceAmount);
        var payment = Assert.Single(invoice.Payments);
        Assert.Equal(PaymentMode.Cash, payment.Mode);
        Assert.Equal(invoice.GrandTotal, payment.Amount);
        Assert.True(invoice.GrandTotal > 0m);

        var customer = await db.Parties.SingleAsync(p => p.Id == confirmed.CustomerId);
        Assert.Equal("Shree Gajanan Store", customer.Name);
        Assert.Equal("9821444212", customer.Mobile);
        Assert.Equal(0m, customer.OutstandingBalance);           // paid, so nothing owed
    }

    [Fact]
    public async Task ConfirmingTwiceBillsOnlyOnce()
    {
        var order = await ReadyOrderAsync();

        var first = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());
        var second = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        Assert.Equal(first.SalesInvoiceId, second.SalesInvoiceId);
        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.SalesInvoices.CountAsync());
    }

    [Fact]
    public async Task TwoSimultaneousConfirmsStillBillOnlyOnce()
    {
        var order = await ReadyOrderAsync();

        await Task.WhenAll(
            Orders.ConfirmAsync(_companyId, order.Id, Confirm()),
            Orders.ConfirmAsync(_companyId, order.Id, Confirm()),
            Orders.ConfirmAsync(_companyId, order.Id, Confirm()));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.SalesInvoices.CountAsync());
    }

    [Fact]
    public async Task ARetryAfterACrashFindsTheInvoiceInsteadOfBillingAgain()
    {
        var order = await ReadyOrderAsync();
        var confirmed = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        // Simulate the app dying after the invoice was saved but before the order was updated.
        await using (var db = await Factory.CreateDbContextAsync())
        {
            var row = await db.ChatOrders.SingleAsync(o => o.Id == order.Id);
            row.Status = ChatOrderStatus.ReadyToConfirm;
            row.SalesInvoiceId = null;
            row.InvoiceNumber = null;
            row.ConfirmedAtUtc = null;
            await db.SaveChangesAsync();
        }

        var retried = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        Assert.Equal(ChatOrderStatus.Confirmed, retried.Status);
        Assert.Equal(confirmed.SalesInvoiceId, retried.SalesInvoiceId);
        await using var check = await Factory.CreateDbContextAsync();
        Assert.Equal(1, await check.SalesInvoices.CountAsync());
    }

    [Fact]
    public async Task AnOrderThatIsNotReadyCannotBeConfirmed()
    {
        var order = await Orders.CreateAsync(_companyId, null, "needs a price");
        var saved = await Orders.SaveAsync(_companyId, EditOf(order, null, null,
            new ChatOrderLineEdit(null, "Leavit", 3m, 0m, "leavit 3", false)));

        Assert.Equal(ChatOrderStatus.NeedsReview, saved.Status);
        await Assert.ThrowsAsync<ChatOrderException>(
            () => Orders.ConfirmAsync(_companyId, order.Id, Confirm()));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.Equal(0, await db.SalesInvoices.CountAsync());
    }

    [Fact]
    public async Task AnUncertainLineBlocksConfirmingUntilSomeoneChecksIt()
    {
        var order = await Orders.CreateAsync(_companyId, null, "unsure");
        var unsure = await Orders.SaveAsync(_companyId, EditOf(order, null, null,
            new ChatOrderLineEdit(_catalog[0].Id, _catalog[0].Name, 1m, 10m, "x", LowConfidence: true)));
        Assert.Equal(ChatOrderStatus.NeedsReview, unsure.Status);

        var checkedOrder = await Orders.SaveAsync(_companyId, EditOf(unsure, null, null,
            new ChatOrderLineEdit(_catalog[0].Id, _catalog[0].Name, 1m, 10m, "x", LowConfidence: false)));
        Assert.Equal(ChatOrderStatus.ReadyToConfirm, checkedOrder.Status);
    }

    [Fact]
    public async Task AConfirmedOrderCanNeitherBeEditedNorDeleted()
    {
        var order = await ReadyOrderAsync();
        var confirmed = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        await Assert.ThrowsAsync<ChatOrderException>(() => Orders.SaveAsync(_companyId,
            EditOf(confirmed, "changed", null, ProductLine(0, 1m, 1m))));
        await Assert.ThrowsAsync<ChatOrderException>(() => Orders.DeleteAsync(_companyId, order.Id));
    }

    [Fact]
    public async Task ADraftOrderCanBeDeletedWithoutAffectingOthers()
    {
        var keep = await ReadyOrderAsync("keep");
        var drop = await ReadyOrderAsync("drop");

        await Orders.DeleteAsync(_companyId, drop.Id);

        Assert.Null(await Orders.GetAsync(_companyId, drop.Id));
        Assert.NotNull(await Orders.GetAsync(_companyId, keep.Id));
    }

    [Fact]
    public async Task DuplicatingMakesAFreshUnconfirmedOrder()
    {
        var order = await ReadyOrderAsync();
        var confirmed = await Orders.ConfirmAsync(_companyId, order.Id, Confirm());

        var copy = await Orders.DuplicateAsync(_companyId, confirmed.Id);

        Assert.NotEqual(confirmed.Id, copy.Id);
        Assert.NotEqual(confirmed.OrderGuid, copy.OrderGuid);
        Assert.NotEqual(confirmed.Number, copy.Number);
        Assert.Equal(ChatOrderStatus.ReadyToConfirm, copy.Status);
        Assert.Null(copy.SalesInvoiceId);
        Assert.Equal(2, copy.Lines.Count);
    }

    [Fact]
    public async Task UnlistedItemsBecomeProductsOnlyWhenAsked()
    {
        async Task<ChatOrder> OrderWithUnlisted(string name)
        {
            var o = await Orders.CreateAsync(_companyId, null, name);
            return await Orders.SaveAsync(_companyId, EditOf(o, null, null,
                new ChatOrderLineEdit(null, name, 2m, 12m, name, false)));
        }

        var plain = await Orders.ConfirmAsync(_companyId, (await OrderWithUnlisted("Leavit Plain")).Id, Confirm(false));
        var saved = await Orders.ConfirmAsync(_companyId, (await OrderWithUnlisted("Leavit Saved")).Id, Confirm(true));

        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Products.AnyAsync(p => p.Name == "Leavit Plain"));
        Assert.True(await db.Products.AnyAsync(p => p.Name == "Leavit Saved"));

        var plainLine = await db.SalesInvoiceLines.SingleAsync(l => l.SalesInvoiceId == plain.SalesInvoiceId);
        var savedLine = await db.SalesInvoiceLines.SingleAsync(l => l.SalesInvoiceId == saved.SalesInvoiceId);
        Assert.Null(plainLine.ProductId);
        Assert.Equal("Leavit Plain", plainLine.ProductName);
        Assert.NotNull(savedLine.ProductId);
    }

    [Fact]
    public async Task ManyOrdersPageSearchAndFilterCorrectly()
    {
        for (var i = 1; i <= 120; i++)
        {
            var o = await Orders.CreateAsync(_companyId, null, $"message {i}");
            if (i % 4 == 0)
                await Orders.SaveAsync(_companyId, EditOf(o, $"Shop {i}", null, ProductLine(0, 1m, 5m)));
        }

        var page1 = await Orders.ListAsync(_companyId, new ChatOrderQuery(Take: 50));
        var page3 = await Orders.ListAsync(_companyId, new ChatOrderQuery(Skip: 100, Take: 50));
        Assert.Equal(120, page1.Total);
        Assert.Equal(50, page1.Rows.Count);
        Assert.Equal(20, page3.Rows.Count);
        Assert.Equal(120, page1.Rows[0].Number);                 // newest first

        var ready = await Orders.ListAsync(_companyId, new ChatOrderQuery(Status: ChatOrderStatus.ReadyToConfirm));
        Assert.Equal(30, ready.Total);

        var shop = await Orders.ListAsync(_companyId, new ChatOrderQuery(Search: "Shop 40"));
        Assert.Equal(40, Assert.Single(shop.Rows).Number);

        var counts = await Orders.CountsAsync(_companyId);
        Assert.Equal(120, counts.Total);
        Assert.Equal(30, counts.ReadyToConfirm);
        Assert.Equal(90, counts.Draft);
    }

    private static int PageCount(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Matches(
            Encoding.Latin1.GetString(pdf), @"/Type\s*/Page(?![s\w])").Count;

    [Fact]
    public async Task ABatchPdfHoldsEveryConfirmedBillOnceAndNothingElse()
    {
        var ids = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var o = await ReadyOrderAsync($"order {i}", $"Shop {i}", null);
            ids.Add((await Orders.ConfirmAsync(_companyId, o.Id, Confirm())).SalesInvoiceId!.Value);
        }

        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var invoices = await db.SalesInvoices.Include(i => i.Lines).Include(i => i.Payments)
            .Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id).ToListAsync();

        var pdf = new InvoicePdfService();
        var items = invoices
            .Select(i => new InvoicePrintItem(i, null, PrintStrings.English, "en")).ToList();

        var batch = pdf.RenderBatch(company, items);
        var separately = invoices.Sum(i => PageCount(pdf.Render(company, i)));

        Assert.StartsWith("%PDF", Encoding.Latin1.GetString(batch, 0, 4));
        Assert.True(PageCount(batch) >= 3);                         // at least one page per bill
        Assert.Equal(separately, PageCount(batch));                // exactly the same pages, combined
    }

    [Fact]
    public async Task OrdersLeftProcessingAfterACrashAreMarkedFailed()
    {
        var order = await Orders.CreateAsync(_companyId, null, "text");
        await using (var db = await Factory.CreateDbContextAsync())
        {
            var row = await db.ChatOrders.SingleAsync(o => o.Id == order.Id);
            row.Status = ChatOrderStatus.Processing;
            await db.SaveChangesAsync();
        }

        await Orders.RecoverInterruptedAsync(_companyId);

        var after = (await Orders.GetAsync(_companyId, order.Id))!;
        Assert.Equal(ChatOrderStatus.Failed, after.Status);
        Assert.Equal("text", after.OriginalText);
    }

    [Fact]
    public async Task CreateBatchCreatesTwentySequentialDraftOrders()
    {
        var drafts = new List<NewChatOrderDraft>();
        for (int i = 1; i <= 20; i++)
        {
            drafts.Add(new NewChatOrderDraft($"Shop {i}", $"98200112{i:D2}", $"Item {i} 1"));
        }

        var created = await Orders.CreateBatchAsync(_companyId, null, drafts);

        Assert.Equal(20, created.Count);
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal($"Shop {i + 1}", created[i].CustomerName);
            Assert.Equal($"98200112{i + 1:D2}", created[i].CustomerPhone);
            Assert.Equal(ChatOrderStatus.Draft, created[i].Status);
            if (i > 0)
            {
                Assert.Equal(created[i - 1].Number + 1, created[i].Number);
            }
        }
    }
}
