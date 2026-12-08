// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings.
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
using FmcgErp.Printing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Full credit bills, the customer ledger, split payment limits, daily reconciliation and sales
/// returns.
///
/// The rule underneath the returns work is that the original bill is never touched: a return is
/// a separate document that offsets it, and both stay on the record.
/// </summary>
public class ReturnsAndCreditTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-ret-{Guid.NewGuid():N}.db");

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
        services.AddSingleton<ISalesReturnService, SalesReturnService>();
        services.AddSingleton<IVoucherService, VoucherService>();
        services.AddSingleton<IFinancialSummaryService, FinancialSummaryService>();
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
    private ICustomerLedgerService Ledger => _services.GetRequiredService<ICustomerLedgerService>();
    private ISalesReturnService Returns => _services.GetRequiredService<ISalesReturnService>();
    private IFinancialSummaryService Summary =>
        _services.GetRequiredService<IFinancialSummaryService>();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private BillingViewModel CreateViewModel() => new(
        Lookup,
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _session,
        new FakeAppSettings(),
        _services.GetRequiredService<IHeldBillService>(),
        Factory);

    private async Task<ProductLookup> LaysAsync()
    {
        var created = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Lays 50g", Barcode = "890123456001",
            WholesalePrice = 17m, RetailPrice = 18m, FeriwalaPrice = 16m,
        });

        return (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, created.Id))!;
    }

    /// <summary>10 × Lays at 18 = 180, entirely on the customer's account.</summary>
    private async Task<(SalesInvoice Invoice, Party Customer)> CreditBillAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        vm.ActiveTab!.Customer = customer;
        vm.AddProduct(lays, 10m);
        vm.ActiveTab.Lines[0].UnitPrice = 18m;

        var invoice = await vm.CheckoutAsync([]);          // nothing received
        return (invoice!, customer);
    }

    // ═════════════════ 17. FULL CREDIT / UDHAAR ═════════════════

    [Fact]
    public async Task AWholeBillCanGoOnTheCustomersAccount()
    {
        var (invoice, customer) = await CreditBillAsync();

        Assert.Equal(180m, invoice.GrandTotal);
        Assert.Equal(0m, invoice.PaidAmount);
        Assert.Equal(180m, invoice.BalanceAmount);

        Assert.Equal(180m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));

        // No tender rows at all: nothing was received.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.Empty(await db.SalesPayments.Where(p => p.SalesInvoiceId == invoice.Id).ToListAsync());
    }

    [Fact]
    public async Task ACreditBillKeepsEverythingItWasSoldWith()
    {
        var (invoice, customer) = await CreditBillAsync();

        await using var db = await Factory.CreateDbContextAsync();
        var saved = await db.SalesInvoices
            .Include(i => i.Lines)
            .FirstAsync(i => i.Id == invoice.Id);

        Assert.False(string.IsNullOrWhiteSpace(saved.InvoiceNumber));
        Assert.Equal(customer.Id, saved.CustomerId);
        Assert.Equal(InvoiceStatus.Completed, saved.Status);
        Assert.Equal(10m, saved.Lines[0].Quantity);
        Assert.Equal(18m, saved.Lines[0].UnitPrice);
        Assert.True(saved.InvoiceDateUtc > DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task CreditIsNeverCountedAsMoneyReceived()
    {
        await CreditBillAsync();

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(180m, s.Sales);
        Assert.Equal(180m, s.SoldOnCredit);
        Assert.Equal(0m, s.SoldForCash);
        Assert.Equal(0m, s.SoldForOnline);
        Assert.Equal(0m, s.TotalReceived);
        Assert.Equal(180m, s.CustomerOutstanding);
    }

    // ═════════════════ 18. LEDGER ═════════════════

    [Fact]
    public async Task TheLedgerRunsBillsAndReceiptsDownToABalance()
    {
        var (_, customer) = await CreditBillAsync();

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 50m }, _session.User?.Id);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, customer.Id);

        Assert.NotNull(ledger);
        Assert.Equal(130m, ledger!.Outstanding);
        Assert.Contains(ledger.Entries, e => e.Charged == 180m);
        Assert.Contains(ledger.Entries, e => e.Paid == 50m);
    }

    [Fact]
    public async Task TheOutstandingListShowsOnlyCustomersWhoOweSomething()
    {
        var (_, customer) = await CreditBillAsync();

        var withDues = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: true);

        Assert.Contains(withDues, p => p.Id == customer.Id && p.Outstanding == 180m);
        Assert.All(withDues, p => Assert.True(p.Outstanding > 0m));
    }

    // ═════════════════ 21. DAILY RECONCILIATION ═════════════════

    [Fact]
    public async Task ReconciliationSeparatesCashUpiAndCredit()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);

        // A 10,000 bill: 3,000 cash, 2,000 UPI, 5,000 left owing.
        var big = await Products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Case", RetailPrice = 10000m });

        vm.ActiveTab!.Customer = customer;
        vm.AddProduct(
            (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, big.Id))!, 1m);
        vm.ActiveTab.Lines[0].UnitPrice = 10000m;

        await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 3000m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 2000m },
        ]);

        // Plus a collection against the old dues.
        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 1500m }, _session.User?.Id);

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(10000m, s.Sales);
        Assert.Equal(3000m, s.SoldForCash);
        Assert.Equal(2000m, s.SoldForOnline);
        Assert.Equal(5000m, s.SoldOnCredit);
        Assert.Equal(1500m, s.CustomerPaymentsReceived);

        // Money that actually arrived: 3,000 + 2,000 + 1,500. The 5,000 credit is not money.
        Assert.Equal(6500m, s.TotalReceived);
        Assert.Equal(4500m, s.CashIn);
        Assert.Equal(2000m, s.BankIn);

        _ = lays;
    }

    [Fact]
    public async Task ReconciliationCountsCancelledBillsWithoutBillingThem()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 5m);
        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 90m }]);

        await using (var db = await Factory.CreateDbContextAsync())
        {
            var saved = await db.SalesInvoices.FirstAsync(i => i.Id == invoice!.Id);
            saved.Status = InvoiceStatus.Cancelled;
            await db.SaveChangesAsync();
        }

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(1, s.CancelledBills);
        Assert.Equal(0, s.BillCount);
        Assert.Equal(0m, s.Sales);
    }

    // ═════════════════ 22. SALES RETURNS ═════════════════

    /// <summary>A settled bill: 10 Lays at 18 and 20 Parle at 10, paid in cash.</summary>
    private async Task<SalesInvoice> PaidBillAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var lays = await LaysAsync();
        var parle = await Products.CreateAsync(_session.CompanyId, new NewProduct
        {
            Name = "Parle-G", Barcode = "890999999999", RetailPrice = 10m,
        });

        vm.AddProduct(lays, 10m);
        vm.AddProduct(
            (await Lookup.GetByIdAsync(_session.CompanyId, _session.WarehouseId, parle.Id))!, 20m);

        return (await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 380m }]))!;
    }

    [Fact]
    public async Task AnOriginalBillCanBeFoundByNumberCustomerOrProduct()
    {
        var invoice = await PaidBillAsync();

        Assert.Contains(await Returns.SearchBillsAsync(
            _session.CompanyId, invoice.InvoiceNumber, null, null), b => b.InvoiceId == invoice.Id);

        Assert.Contains(await Returns.SearchBillsAsync(
            _session.CompanyId, "Lays", null, null), b => b.InvoiceId == invoice.Id);

        Assert.Contains(await Returns.SearchBillsAsync(
            _session.CompanyId, null, Today, Today), b => b.InvoiceId == invoice.Id);
    }

    [Fact]
    public async Task ReturningPartOfALineLeavesTheRestReturnable()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var lays = bill.Lines.First(l => l.ProductName == "Lays 50g");
        Assert.Equal(10m, lays.Returnable);

        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.RefundCash,
            Items = { new ReturnItem(lays.InvoiceLineId, 2m) },
        }, _session.User?.Id);

        Assert.Equal(36m, created.ReturnAmount);            // 2 × 18
        Assert.StartsWith("SR/", created.ReturnNumber);

        var after = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;
        var line = after.Lines.First(l => l.ProductName == "Lays 50g");

        Assert.Equal(2m, line.AlreadyReturned);
        Assert.Equal(8m, line.Returnable);

        // The other line is untouched.
        Assert.Equal(20m, after.Lines.First(l => l.ProductName == "Parle-G").Returnable);
    }

    [Fact]
    public async Task ReturningMoreThanRemainsIsRefused()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;
        var lays = bill.Lines.First(l => l.ProductName == "Lays 50g");

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(lays.InvoiceLineId, 3m) },
        }, null);

        // 10 sold, 3 back, so 8 must be refused.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Returns.CreateAsync(_session.CompanyId, new ReturnEntry
            {
                InvoiceId = invoice.Id,
                Items = { new ReturnItem(lays.InvoiceLineId, 8m) },
            }, null));

        Assert.Contains("exceeds remaining returnable quantity", ex.Message);

        // And nothing was written: still only the first return.
        Assert.Single(await Returns.GetReturnsAsync(_session.CompanyId, invoice.Id));
    }

    [Fact]
    public async Task AReturnNeverAltersTheOriginalBill()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.RefundCash,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, null);

        await using var db = await Factory.CreateDbContextAsync();
        var original = await db.SalesInvoices
            .Include(i => i.Lines)
            .FirstAsync(i => i.Id == invoice.Id);

        Assert.Equal(380m, original.GrandTotal);
        Assert.Equal(380m, original.PaidAmount);
        Assert.Equal(InvoiceStatus.Completed, original.Status);
        Assert.Equal(10m, original.Lines.First(l => l.ProductName == "Lays 50g").Quantity);
    }

    [Fact]
    public async Task ReturningAgainstACreditBillReducesWhatIsOwed()
    {
        var (invoice, customer) = await CreditBillAsync();
        Assert.Equal(180m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));

        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.AgainstOutstanding,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },   // 2 × 18 = 36
        }, _session.User?.Id);

        Assert.Equal(144m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task AReturnNeverPushesACustomerIntoNegativeOutstanding()
    {
        var (invoice, customer) = await CreditBillAsync();

        // Settle the bill in full first, so nothing is owed.
        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 180m }, null);
        Assert.Equal(0m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));

        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.AgainstOutstanding,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 5m) },
        }, null);

        // There is no customer-advance concept here, so the balance stops at zero.
        Assert.Equal(0m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task ReturningEverythingIsAllowedButOnlyWhenChosen()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.RefundCash,
            Items = bill.Lines.Select(l => new ReturnItem(l.InvoiceLineId, l.Returnable)).ToList(),
        }, null);

        Assert.Equal(380m, created.ReturnAmount);

        var after = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;
        Assert.All(after.Lines, l => Assert.False(l.CanReturn));
    }

    [Fact]
    public async Task AReturnIsValuedAtTheRateItWasSoldAtNotTodaysPrice()
    {
        var vm = CreateViewModel();
        var lays = await LaysAsync();

        vm.AddProduct(lays, 10m);
        vm.ActiveTab!.Lines[0].UnitPrice = 15m;              // negotiated down that day
        var invoice = await vm.CheckoutAsync(
            [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 150m }]);

        // Price goes up afterwards.
        await Products.UpdateAsync(lays.Id, new NewProduct
        {
            Name = "Lays 50g", WholesalePrice = 30m, RetailPrice = 32m, FeriwalaPrice = 28m,
        }, isActive: true);

        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice!.Id))!;
        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, null);

        Assert.Equal(30m, created.ReturnAmount);            // 2 × 15, not 2 × 32
    }

    [Fact]
    public async Task ReturnHistoryRecordsWhoWhatAndWhy()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.RefundCash,
            Reason = "Packets were crushed",
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, _session.User?.Id);

        var row = Assert.Single(await Returns.GetReturnsAsync(_session.CompanyId, invoice.Id));

        Assert.StartsWith("SR/", row.ReturnNumber);
        Assert.Equal(invoice.InvoiceNumber, row.InvoiceNumber);
        Assert.Equal(36m, row.ReturnAmount);
        Assert.Equal("Packets were crushed", row.Reason);
        Assert.Equal("Refunded in cash", row.SettlementLabel);
        Assert.Equal(1, row.ItemCount);
        Assert.False(string.IsNullOrWhiteSpace(row.UserName));
    }

    [Fact]
    public async Task EveryReturnGetsItsOwnNumber()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var first = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 1m) },
        }, null);

        var second = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 1m) },
        }, null);

        Assert.NotEqual(first.ReturnNumber, second.ReturnNumber);
    }

    [Fact]
    public async Task AnEmptyReturnIsRefused()
    {
        var invoice = await PaidBillAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Returns.CreateAsync(_session.CompanyId, new ReturnEntry
            {
                InvoiceId = invoice.Id,
                Items = { new ReturnItem(1, 0m) },
            }, null));

        Assert.Empty(await Returns.GetReturnsAsync(_session.CompanyId, invoice.Id));
    }

    [Fact]
    public async Task AReturnIsWrittenToTheAuditTrail()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, _session.User?.Id);

        var trail = await Summary.GetAuditTrailAsync(_session.CompanyId, null, null);
        var entry = Assert.Single(trail, a => a.Action == "SalesReturn");

        Assert.Equal(created.Id.ToString(), entry.EntityId);
        Assert.Contains(created.ReturnNumber, entry.Details);
        Assert.Contains(invoice.InvoiceNumber, entry.Details);
    }

    [Fact]
    public async Task ReturnsShowUpInTheDailyReconciliation()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.RefundCash,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, null);

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(36m, s.Returns);

        // The original sale is still a sale; the return is reported beside it, not deducted
        // from it, so both figures stay answerable.
        Assert.Equal(380m, s.Sales);
    }

    /// <summary>This shop keeps no godown stock, so a return must not try to put any back.</summary>
    [Fact]
    public async Task AReturnDoesNotTouchStock()
    {
        var invoice = await PaidBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        await using (var before = await Factory.CreateDbContextAsync())
        {
            var movementsBefore = await before.StockLedgers.CountAsync();

            await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
            {
                InvoiceId = invoice.Id,
                Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
            }, null);

            await using var after = await Factory.CreateDbContextAsync();
            Assert.Equal(movementsBefore, await after.StockLedgers.CountAsync());
        }
    }

    // ═════════════════ PRIVACY ═════════════════

    [Theory]
    [InlineData(ThermalPaper.Mm58, 32)]
    [InlineData(ThermalPaper.Mm80, 48)]
    public async Task ThePrintedCreditNoteFitsThePaperAndKeepsThePriceBandPrivate(
        ThermalPaper paper, int width)
    {
        var (invoice, _) = await CreditBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Settlement = ReturnSettlement.AgainstOutstanding,
            Reason = "Packets crushed",
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, _session.User?.Id);

        var stored = (await Returns.GetAsync(_session.CompanyId, created.Id))!;
        var company = new Company { Name = "Abirami Biscuit Stall", City = "Thuckalay" };

        var text = ThermalReceiptBuilder.PreviewCreditNote(company, stored, paper);

        Assert.Contains("CREDIT NOTE", text);
        Assert.Contains("Lays 50g", text);
        Assert.Contains("36.00", text);                       // 2 × 18
        Assert.Contains("Packets crushed", text);

        // The original bill it offsets is named, so the two can be reconciled.
        Assert.Contains("Against Bill:", text);

        foreach (var forbidden in new[]
                 {
                     "Wholesale", "Retail", "Feriwala",
                     "Customer Type", "Price Level", "Price Category",
                 })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.All(text.Split('\n').Select(l => l.TrimEnd('\r')),
            line => Assert.True(line.Length <= width,
                $"Credit note overflows {width} chars on {(int)paper}mm: '{line}' ({line.Length})"));
    }

    [Fact]
    public async Task AReturnRecordNeverCarriesTheCustomersPriceBand()
    {
        var (invoice, _) = await CreditBillAsync();
        var bill = (await Returns.GetBillAsync(_session.CompanyId, invoice.Id))!;

        var created = await Returns.CreateAsync(_session.CompanyId, new ReturnEntry
        {
            InvoiceId = invoice.Id,
            Items = { new ReturnItem(bill.Lines[0].InvoiceLineId, 2m) },
        }, null);

        var stored = (await Returns.GetAsync(_session.CompanyId, created.Id))!;

        // Everything a credit note would print, checked for the words that must never appear.
        var printable = string.Join(" ", new[]
        {
            stored.ReturnNumber, stored.InvoiceNumber, stored.CustomerName,
            stored.Reason ?? "", stored.ReturnAmount.ToString("N2"),
        }.Concat(stored.Lines.Select(l => $"{l.ProductName} {l.Quantity} {l.UnitPrice}")));

        foreach (var forbidden in new[]
                 {
                     "Wholesale", "Retail", "Feriwala",
                     "Customer Type", "Price Level", "Price Category",
                 })
        {
            Assert.DoesNotContain(forbidden, printable, StringComparison.OrdinalIgnoreCase);
        }
    }
}

