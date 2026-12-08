using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Bill History's edit and delete both have to leave stock, the customer ledger and the audit
/// trail exactly as if the correction had been the original sale — these tests drive the real
/// services against a real SQLite file to prove that, not just that a number changed.
/// </summary>
public class BillHistoryServiceTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;

    private const string LaysBarcode = "8901234500059"; // MRP 20, GST 5%

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-test-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IBillHistoryService, BillHistoryService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private async Task<(int CompanyId, int WarehouseId)> ContextIdsAsync()
    {
        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var warehouse = await db.Warehouses.FirstAsync();
        return (company.Id, warehouse.Id);
    }

    private async Task<SalesInvoice> SaveSampleBillAsync(
        int companyId, int warehouseId, decimal quantity = 3m, int? customerId = null,
        string customerName = "Walk-in")
    {
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();
        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        return await billing.SaveAsync(new BillDraft
        {
            CompanyId = companyId,
            WarehouseId = warehouseId,
            CustomerId = customerId,
            CustomerName = customerName,
            Lines =
            {
                new BillDraftLine
                {
                    ProductId = product.Id,
                    ProductName = product.Name,
                    HsnCode = product.HsnCode,
                    UomCode = product.UomCode,
                    Quantity = quantity,
                    UnitPrice = product.Mrp,
                    Mrp = product.Mrp,
                    CostPrice = product.PurchasePrice,
                    GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
            Payments = { new BillDraftPayment { Mode = PaymentMode.Cash, Amount = product.Mrp * quantity } },
        });
    }

    [Fact]
    public async Task SearchFindsASavedBillAndExcludesCancelledOnes()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();

        var invoice = await SaveSampleBillAsync(companyId, warehouseId);

        var rows = await history.SearchAsync(companyId, new BillHistoryFilter());
        Assert.Contains(rows, r => r.Id == invoice.Id);

        await history.DeleteAsync(companyId, invoice.Id, null, UserRole.Owner, "test cleanup");

        var afterDelete = await history.SearchAsync(companyId, new BillHistoryFilter());
        Assert.DoesNotContain(afterDelete, r => r.Id == invoice.Id);

        var deleted = await history.SearchAsync(companyId, new BillHistoryFilter(), deletedOnly: true);
        Assert.Contains(deleted, r => r.Id == invoice.Id);
    }

    [Fact]
    public async Task SearchFiltersByInvoiceNumberCustomerAndProduct()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();

        var invoice = await SaveSampleBillAsync(companyId, warehouseId, customerName: "ABC Stores");

        var byNumber = await history.SearchAsync(
            companyId, new BillHistoryFilter(SearchText: invoice.InvoiceNumber));
        Assert.Single(byNumber);

        var byCustomer = await history.SearchAsync(
            companyId, new BillHistoryFilter(SearchText: "ABC"));
        Assert.Contains(byCustomer, r => r.Id == invoice.Id);

        var byProduct = await history.SearchAsync(
            companyId, new BillHistoryFilter(SearchText: "Lays"));
        Assert.Contains(byProduct, r => r.Id == invoice.Id);

        var byMiss = await history.SearchAsync(
            companyId, new BillHistoryFilter(SearchText: "NoSuchThingAtAll"));
        Assert.Empty(byMiss);
    }

    [Fact]
    public async Task SearchFiltersByDateRange()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var invoice = await SaveSampleBillAsync(companyId, warehouseId);

        var today = DateOnly.FromDateTime(DateTime.Now);

        var inRange = await history.SearchAsync(
            companyId, new BillHistoryFilter(From: today, To: today));
        Assert.Contains(inRange, r => r.Id == invoice.Id);

        var outOfRange = await history.SearchAsync(
            companyId, new BillHistoryFilter(From: today.AddDays(-10), To: today.AddDays(-1)));
        Assert.DoesNotContain(outOfRange, r => r.Id == invoice.Id);
    }

    [Fact]
    public async Task EditingABillRecalculatesStockAndTotals()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var lookup = _services.GetRequiredService<IProductLookupService>();

        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;
        var invoice = await SaveSampleBillAsync(companyId, warehouseId, quantity: 3m);

        await using (var db = await Factory.CreateDbContextAsync())
        {
            var onHandAfterSale = await db.StockLevels
                .Where(s => s.ProductId == product.Id).SumAsync(s => s.Quantity);
            Assert.Equal(97m, onHandAfterSale); // 100 - 3
        }

        // Correct a typo: it should have been 5, not 3.
        var edited = await history.EditAsync(companyId, invoice.Id, new BillEditRequest
        {
            CustomerId = null,
            CustomerName = "Walk-in",
            Lines =
            {
                new BillEditLine
                {
                    ProductId = product.Id,
                    ProductName = product.Name,
                    HsnCode = product.HsnCode,
                    UomCode = product.UomCode,
                    Quantity = 5m,
                    UnitPrice = product.Mrp,
                    Mrp = product.Mrp,
                    CostPrice = product.PurchasePrice,
                    GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
            Payments = { new BillDraftPayment { Mode = PaymentMode.Cash, Amount = product.Mrp * 5m } },
            Reason = "Quantity typo",
        }, editedByUserId: null, actingRole: UserRole.Owner);

        Assert.Equal(product.Mrp * 5m, edited.GrandTotal);

        await using var check = await Factory.CreateDbContextAsync();
        var onHandAfterEdit = await check.StockLevels
            .Where(s => s.ProductId == product.Id).SumAsync(s => s.Quantity);
        Assert.Equal(95m, onHandAfterEdit); // 100 - 5, never 100 - 3 - 5

        var audit = await check.AuditLogs.SingleAsync(a => a.Action == "BillEdited");
        Assert.Contains("Quantity typo", audit.Details);

        // The invoice number and original date must survive the edit untouched.
        Assert.Equal(invoice.InvoiceNumber, edited.InvoiceNumber);
        Assert.Equal(invoice.InvoiceDateUtc, edited.InvoiceDateUtc);
    }

    [Fact]
    public async Task EditingABillMovesCreditWhenTheCustomerChanges()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        int oldCustomerId, newCustomerId;
        await using (var db = await Factory.CreateDbContextAsync())
        {
            oldCustomerId = (await db.Parties.FirstAsync(p => p.Type == PartyType.Customer)).Id;

            var second = new Party
            {
                CompanyId = companyId, Type = PartyType.Customer, Name = "Customer B (test)",
            };
            db.Parties.Add(second);
            await db.SaveChangesAsync();
            newCustomerId = second.Id;
        }

        // Sold fully on credit to the first customer.
        var billing = _services.GetRequiredService<IBillingService>();
        var invoice = await billing.SaveAsync(new BillDraft
        {
            CompanyId = companyId,
            WarehouseId = warehouseId,
            CustomerId = oldCustomerId,
            CustomerName = "Customer A",
            Lines =
            {
                new BillDraftLine
                {
                    ProductId = product.Id, ProductName = product.Name, HsnCode = product.HsnCode,
                    UomCode = product.UomCode, Quantity = 2m, UnitPrice = product.Mrp,
                    Mrp = product.Mrp, CostPrice = product.PurchasePrice, GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
        });

        await using (var db = await Factory.CreateDbContextAsync())
        {
            var oldCustomer = await db.Parties.FirstAsync(p => p.Id == oldCustomerId);
            Assert.Equal(invoice.GrandTotal, oldCustomer.OutstandingBalance);
        }

        // Turns out it was actually sold to the second customer, still fully on credit.
        await history.EditAsync(companyId, invoice.Id, new BillEditRequest
        {
            CustomerId = newCustomerId,
            CustomerName = "Customer B",
            Lines =
            {
                new BillEditLine
                {
                    ProductId = product.Id, ProductName = product.Name, HsnCode = product.HsnCode,
                    UomCode = product.UomCode, Quantity = 2m, UnitPrice = product.Mrp,
                    Mrp = product.Mrp, CostPrice = product.PurchasePrice, GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
            Reason = "Wrong customer picked at billing",
        }, editedByUserId: null, actingRole: UserRole.Admin);

        await using var check = await Factory.CreateDbContextAsync();
        var oldAfter = await check.Parties.FirstAsync(p => p.Id == oldCustomerId);
        var newAfter = await check.Parties.FirstAsync(p => p.Id == newCustomerId);

        Assert.Equal(0m, oldAfter.OutstandingBalance);
        Assert.Equal(invoice.GrandTotal, newAfter.OutstandingBalance);
    }

    [Fact]
    public async Task CashierCannotEditOrDeleteABill()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var invoice = await SaveSampleBillAsync(companyId, warehouseId);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            history.EditAsync(companyId, invoice.Id, new BillEditRequest
            {
                Lines = { new BillEditLine { ProductName = "X", Quantity = 1m, UnitPrice = 1m } },
            }, null, UserRole.Cashier));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            history.DeleteAsync(companyId, invoice.Id, null, UserRole.Cashier, "attempted bypass"));

        // Neither attempt may have touched the bill.
        var rows = await history.SearchAsync(companyId, new BillHistoryFilter());
        Assert.Contains(rows, r => r.Id == invoice.Id && r.Status == InvoiceStatus.Completed);
    }

    [Fact]
    public async Task DeletingABillReversesStockAndCustomerBalanceAndKeepsTheAudit()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        int customerId;
        await using (var db = await Factory.CreateDbContextAsync())
            customerId = (await db.Parties.FirstAsync(p => p.Type == PartyType.Customer)).Id;

        var billing = _services.GetRequiredService<IBillingService>();
        var invoice = await billing.SaveAsync(new BillDraft
        {
            CompanyId = companyId,
            WarehouseId = warehouseId,
            CustomerId = customerId,
            CustomerName = "Credit Customer",
            Lines =
            {
                new BillDraftLine
                {
                    ProductId = product.Id, ProductName = product.Name, HsnCode = product.HsnCode,
                    UomCode = product.UomCode, Quantity = 4m, UnitPrice = product.Mrp,
                    Mrp = product.Mrp, CostPrice = product.PurchasePrice, GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
        });

        await history.DeleteAsync(companyId, invoice.Id, null, UserRole.Owner, "Customer disputed the sale");

        await using var db2 = await Factory.CreateDbContextAsync();

        var onHand = await db2.StockLevels
            .Where(s => s.ProductId == product.Id).SumAsync(s => s.Quantity);
        Assert.Equal(100m, onHand); // back to the opening 100 — nothing sold

        var customer = await db2.Parties.FirstAsync(p => p.Id == customerId);
        Assert.Equal(0m, customer.OutstandingBalance);

        var cancelled = await db2.SalesInvoices.FirstAsync(i => i.Id == invoice.Id);
        Assert.Equal(InvoiceStatus.Cancelled, cancelled.Status);

        // The original lines are never actually removed — the audit view depends on that.
        var lineCount = await db2.SalesInvoiceLines.CountAsync(l => l.SalesInvoiceId == invoice.Id);
        Assert.Equal(1, lineCount);

        var audit = await db2.AuditLogs.SingleAsync(a => a.Action == "BillDeleted");
        Assert.Contains("Customer disputed the sale", audit.Details);
        Assert.Contains(invoice.InvoiceNumber, audit.Details);
    }

    [Fact]
    public async Task DeletingABillWithoutAReasonIsRejected()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var invoice = await SaveSampleBillAsync(companyId, warehouseId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            history.DeleteAsync(companyId, invoice.Id, null, UserRole.Owner, ""));
    }

    [Fact]
    public async Task DeletingAnAlreadyDeletedBillIsRejected()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();
        var invoice = await SaveSampleBillAsync(companyId, warehouseId);

        await history.DeleteAsync(companyId, invoice.Id, null, UserRole.Owner, "first delete");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            history.DeleteAsync(companyId, invoice.Id, null, UserRole.Owner, "second delete"));
    }

    [Fact]
    public async Task GetDayInvoicesReturnsOnlyCompletedBillsForGivenDate()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();

        var bill = await SaveSampleBillAsync(companyId, warehouseId);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var todayBills = await history.GetDayInvoicesAsync(companyId, today);

        Assert.NotEmpty(todayBills);
        Assert.Contains(todayBills, b => b.Id == bill.Id);
        Assert.NotEmpty(todayBills[0].Lines);
        Assert.NotEmpty(todayBills[0].Payments);

        var yesterdayBills = await history.GetDayInvoicesAsync(companyId, today.AddDays(-1));
        Assert.DoesNotContain(yesterdayBills, b => b.Id == bill.Id);
    }

    [Fact]
    public async Task GetDayInvoicesExcludesCancelledBills()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var history = _services.GetRequiredService<IBillHistoryService>();

        var bill = await SaveSampleBillAsync(companyId, warehouseId);
        await history.DeleteAsync(companyId, bill.Id, null, UserRole.Owner, "Test cancel");

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var todayBills = await history.GetDayInvoicesAsync(companyId, today);

        Assert.DoesNotContain(todayBills, b => b.Id == bill.Id);
    }
}
