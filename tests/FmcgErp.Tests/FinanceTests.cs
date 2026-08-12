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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Customer credit, receipts, vouchers and the financial summary.
///
/// Two rules are checked from every angle here: cash and bank money are never added together,
/// and credit is never counted as money received.
/// </summary>
public class FinanceTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-fin-{Guid.NewGuid():N}.db");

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
        services.AddSingleton<ISalesHistoryService, SalesHistoryService>();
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

    private ICustomerLedgerService Ledger => _services.GetRequiredService<ICustomerLedgerService>();
    private IVoucherService Vouchers => _services.GetRequiredService<IVoucherService>();
    private IFinancialSummaryService Summary =>
        _services.GetRequiredService<IFinancialSummaryService>();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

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

    /// <summary>A ₹10,000 bill: 3,000 cash, 2,000 UPI, 5,000 left on the customer's account.</summary>
    private async Task<(SalesInvoice Invoice, Party Customer)> CreditBillAsync()
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var products = _services.GetRequiredService<IProductService>();
        var created = await products.CreateAsync(_session.CompanyId,
            new NewProduct { Name = "Bulk Case", RetailPrice = 10000m });
        var product = (await _services.GetRequiredService<IProductLookupService>()
            .GetByIdAsync(_session.CompanyId, _session.WarehouseId, created.Id))!;

        var customer = vm.Customers.First(c => c.PriceTier == PriceTier.Wholesale);
        vm.ActiveTab!.Customer = customer;
        vm.AddProduct(product, 1m);
        vm.ActiveTab.Lines[0].UnitPrice = 10000m;

        var invoice = await vm.CheckoutAsync([
            new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 3000m },
            new BillDraftPayment { Mode = PaymentMode.Upi, Amount = 2000m },
        ]);

        return (invoice!, customer);
    }

    // ═════════════════ 1. CUSTOMER CREDIT ═════════════════

    [Fact]
    public async Task ACreditBillRecordsWhatWasPaidAndWhatIsStillOwed()
    {
        var (invoice, customer) = await CreditBillAsync();

        Assert.Equal(10000m, invoice.GrandTotal);
        Assert.Equal(5000m, invoice.PaidAmount);
        Assert.Equal(5000m, invoice.BalanceAmount);

        // And the 5,000 lands on the customer automatically.
        Assert.Equal(5000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task CreatingCreditIsWrittenToTheAuditTrail()
    {
        var (invoice, customer) = await CreditBillAsync();

        var trail = await Summary.GetAuditTrailAsync(_session.CompanyId, null, null);
        var entry = Assert.Single(trail, a => a.Action == "CreditCreated");

        Assert.Equal(invoice.Id.ToString(), entry.EntityId);
        Assert.Contains(customer.Name, entry.Details);
        Assert.Contains("5,000.00", entry.Details);
    }

    // ═════════════════ 2-4. LEDGER AND RECEIPTS ═════════════════

    [Fact]
    public async Task APartialReceiptLeavesTheRestOutstanding()
    {
        var (_, customer) = await CreditBillAsync();

        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);

        Assert.Equal(4000m, receipt.Amount);
        Assert.Equal(1000m, receipt.BalanceAfter);
        Assert.Equal(1000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task PayingTheRestClearsTheAccount()
    {
        var (_, customer) = await CreditBillAsync();

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);
        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Online = 1000m }, _session.User?.Id);

        Assert.Equal(0m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task OneReceiptCanBePartCashAndPartUpi()
    {
        var (_, customer) = await CreditBillAsync();

        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 2500m, Online = 1500m }, _session.User?.Id);

        Assert.Equal(4000m, receipt.Amount);
        Assert.Equal(2500m, receipt.CashAmount);
        Assert.Equal(1500m, receipt.OnlineAmount);
        Assert.Equal(1000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task TheLedgerRunsDownToTheCurrentBalance()
    {
        var (_, customer) = await CreditBillAsync();

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, customer.Id);

        Assert.NotNull(ledger);
        Assert.Equal(1000m, ledger!.Outstanding);

        // The bill charged it and the receipt reduced it.
        Assert.Contains(ledger.Entries, e => e.Charged == 10000m);
        Assert.Contains(ledger.Entries, e => e.Paid == 4000m);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-100, 0)]
    [InlineData(0, -100)]
    public async Task AReceiptRefusesAnEmptyOrNegativeAmount(decimal cash, decimal online)
    {
        var (_, customer) = await CreditBillAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
                new ReceiptEntry { Cash = cash, Online = online }, _session.User?.Id));

        Assert.Equal(5000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    // ═════════════════ 3. OPEN BILLS ═════════════════

    [Fact]
    public async Task TheOpenBillsListShowsWhatEachBillStillOwes()
    {
        var (invoice, customer) = await CreditBillAsync();

        var open = await Ledger.GetOpenBillsAsync(_session.CompanyId, customer.Id);
        var bill = Assert.Single(open);

        Assert.Equal(invoice.Id, bill.InvoiceId);
        Assert.Equal(10000m, bill.GrandTotal);
        Assert.Equal(5000m, bill.Outstanding);
    }

    [Fact]
    public async Task ABillDropsOffTheOpenListOnceAReceiptSettlesIt()
    {
        var (invoice, customer) = await CreditBillAsync();

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id, new ReceiptEntry
        {
            Cash = 5000m,
            Allocations = { new BillAllocation(invoice.Id, 5000m) },
        }, _session.User?.Id);

        Assert.Empty(await Ledger.GetOpenBillsAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task MoneyCannotBePutAgainstBillsBeyondWhatWasActuallyReceived()
    {
        var (invoice, customer) = await CreditBillAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id, new ReceiptEntry
            {
                Cash = 1000m,
                Allocations = { new BillAllocation(invoice.Id, 5000m) },
            }, _session.User?.Id));

        Assert.Equal(5000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    // ═════════════════ 6-7. RECEIPT NUMBERS AND HISTORY ═════════════════

    [Fact]
    public async Task EveryReceiptGetsItsOwnNumber()
    {
        var (_, customer) = await CreditBillAsync();

        var first = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 1000m }, _session.User?.Id);
        var second = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 1000m }, _session.User?.Id);

        Assert.NotEmpty(first.ReceiptNumber);
        Assert.StartsWith("RCP/", first.ReceiptNumber);
        Assert.NotEqual(first.ReceiptNumber, second.ReceiptNumber);
    }

    [Fact]
    public async Task ReceiptHistoryKeepsTheDetailOfEachCollection()
    {
        var (_, customer) = await CreditBillAsync();

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 2500m, Online = 1500m, Reference = "UTR9911" },
            _session.User?.Id);

        var history = await Ledger.GetReceiptsAsync(_session.CompanyId, customer.Id);
        var row = Assert.Single(history);

        Assert.Equal(4000m, row.Amount);
        Assert.Equal(2500m, row.Cash);
        Assert.Equal(1500m, row.Online);
        Assert.Equal("UTR9911", row.Reference);
        Assert.Equal(customer.Name, row.PartyName);
        Assert.False(row.IsReversed);
        Assert.Equal("Cash 2,500.00 · UPI 1,500.00", row.Tenders);
    }

    // ═════════════════ 14. REVERSAL ═════════════════

    [Fact]
    public async Task ReversingAReceiptPutsTheMoneyBackAndKeepsTheRecord()
    {
        var (_, customer) = await CreditBillAsync();

        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);
        Assert.Equal(1000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));

        await Ledger.ReverseReceiptAsync(_session.CompanyId, receipt.Id,
            "Cheque bounced", _session.User?.Id);

        Assert.Equal(5000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));

        // The receipt is still there, marked, not deleted.
        var row = Assert.Single(await Ledger.GetReceiptsAsync(_session.CompanyId, customer.Id));
        Assert.True(row.IsReversed);
        Assert.Equal("Cheque bounced", row.ReversalReason);
        Assert.Equal(4000m, row.Amount);
    }

    [Fact]
    public async Task AReceiptCannotBeReversedTwice()
    {
        var (_, customer) = await CreditBillAsync();

        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);

        await Ledger.ReverseReceiptAsync(_session.CompanyId, receipt.Id, "Bounced", null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.ReverseReceiptAsync(_session.CompanyId, receipt.Id, "Again", null));

        Assert.Equal(5000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    [Fact]
    public async Task AReversalNeedsAReason()
    {
        var (_, customer) = await CreditBillAsync();
        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, _session.User?.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.ReverseReceiptAsync(_session.CompanyId, receipt.Id, "   ", null));

        Assert.Equal(1000m, await Ledger.GetOutstandingAsync(_session.CompanyId, customer.Id));
    }

    // ═════════════════ 8-9. VOUCHERS ═════════════════

    [Fact]
    public async Task AnIncomeVoucherIsNumberedAndStored()
    {
        var voucher = await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Income,
            Category = "Scrap Sale",
            Amount = 1500m,
            Mode = PaymentMode.Cash,
        }, _session.User?.Id);

        Assert.StartsWith("INC/", voucher.VoucherNumber);
        Assert.Equal(1500m, voucher.Amount);

        var rows = await Vouchers.GetAsync(_session.CompanyId, VoucherKind.Income, null, null);
        var row = Assert.Single(rows);
        Assert.Equal("Scrap Sale", row.Category);
        Assert.Equal("Cash", row.ModeLabel);
    }

    [Fact]
    public async Task AnExpenseVoucherIsNumberedSeparatelyFromIncome()
    {
        var income = await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Income, Category = "Commission", Amount = 900m,
        }, null);

        var expense = await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Expense, Category = "Petrol", Amount = 500m,
        }, null);

        Assert.StartsWith("INC/", income.VoucherNumber);
        Assert.StartsWith("EXP/", expense.VoucherNumber);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public async Task AVoucherRefusesAnEmptyOrNegativeAmount(decimal amount)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
            {
                Kind = VoucherKind.Expense, Category = "Petrol", Amount = amount,
            }, null));

        Assert.Empty(await Vouchers.GetAsync(_session.CompanyId, null, null, null));
    }

    [Fact]
    public async Task AVoucherNeedsACategory()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
            {
                Kind = VoucherKind.Expense, Category = "  ", Amount = 500m,
            }, null));
    }

    [Fact]
    public async Task AReversedVoucherStopsCountingButStaysOnTheRecord()
    {
        var voucher = await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Expense, Category = "Petrol", Amount = 500m,
        }, null);

        await Vouchers.ReverseAsync(_session.CompanyId, voucher.Id, "Entered twice", null);

        var row = Assert.Single(await Vouchers.GetAsync(_session.CompanyId, null, null, null));
        Assert.True(row.IsReversed);
        Assert.Equal("Entered twice", row.ReversalReason);

        var summary = await Summary.GetAsync(_session.CompanyId, Today, Today);
        Assert.Equal(0m, summary.Expenses);
    }

    // ═════════════════ 10-12. FINANCIAL SUMMARY ═════════════════

    [Fact]
    public async Task CreditIsCountedAsSalesButNeverAsMoneyReceived()
    {
        await CreditBillAsync();

        var summary = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(10000m, summary.Sales);
        Assert.Equal(3000m, summary.SoldForCash);
        Assert.Equal(2000m, summary.SoldForOnline);
        Assert.Equal(5000m, summary.SoldOnCredit);
        Assert.Equal(5000m, summary.CustomerOutstanding);

        // The 5,000 on account is in neither money column.
        Assert.Equal(3000m, summary.CashIn);
        Assert.Equal(2000m, summary.BankIn);
        Assert.Equal(5000m, summary.TotalReceived);
    }

    [Fact]
    public async Task CashAndBankAreNeverAddedTogether()
    {
        await CreditBillAsync();                       // cash 3,000 · bank 2,000

        var (_, customer) = (default(SalesInvoice), await FirstWholesaleCustomerAsync());
        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 1000m, Online = 500m }, null);

        await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Income, Category = "Scrap Sale",
            Amount = 200m, Mode = PaymentMode.Cash,
        }, null);

        await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Expense, Category = "Petrol",
            Amount = 300m, Mode = PaymentMode.Cash,
        }, null);

        await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Expense, Category = "Transport",
            Amount = 100m, Mode = PaymentMode.Upi,
        }, null);

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        // Cash: 3,000 sale + 1,000 collected + 200 income − 300 expense
        Assert.Equal(4200m, s.CashIn);
        Assert.Equal(300m, s.CashOut);
        Assert.Equal(3900m, s.CashMovement);

        // Bank: 2,000 sale + 500 collected − 100 expense
        Assert.Equal(2500m, s.BankIn);
        Assert.Equal(100m, s.BankOut);
        Assert.Equal(2400m, s.BankMovement);

        // The two never merge into one figure.
        Assert.NotEqual(s.CashMovement, s.NetMovement);
        Assert.Equal(6300m, s.NetMovement);
    }

    [Fact]
    public async Task CollectingOldDuesIsMoneyInWithoutBeingNewSales()
    {
        var (_, customer) = await CreditBillAsync();

        var before = await Summary.GetAsync(_session.CompanyId, Today, Today);

        await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, null);

        var after = await Summary.GetAsync(_session.CompanyId, Today, Today);

        // Sales unchanged — this is old money arriving, not a new sale.
        Assert.Equal(before.Sales, after.Sales);

        Assert.Equal(4000m, after.CustomerPaymentsReceived);
        Assert.Equal(4000m, after.CollectedCash);
        Assert.Equal(before.CashIn + 4000m, after.CashIn);
        Assert.Equal(1000m, after.CustomerOutstanding);
    }

    [Fact]
    public async Task AReversedReceiptStopsCountingAsMoneyReceived()
    {
        var (_, customer) = await CreditBillAsync();

        var receipt = await Ledger.RecordReceiptAsync(_session.CompanyId, customer.Id,
            new ReceiptEntry { Cash = 4000m }, null);

        Assert.Equal(4000m,
            (await Summary.GetAsync(_session.CompanyId, Today, Today)).CollectedCash);

        await Ledger.ReverseReceiptAsync(_session.CompanyId, receipt.Id, "Bounced", null);

        var after = await Summary.GetAsync(_session.CompanyId, Today, Today);
        Assert.Equal(0m, after.CollectedCash);
        Assert.Equal(5000m, after.CustomerOutstanding);
    }

    [Fact]
    public async Task VouchersFeedTheIncomeAndExpenseTotals()
    {
        await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Income, Category = "Scrap Sale",
            Amount = 1500m, Mode = PaymentMode.Cash,
        }, null);

        await Vouchers.CreateAsync(_session.CompanyId, new VoucherEntry
        {
            Kind = VoucherKind.Expense, Category = "Rent",
            Amount = 8000m, Mode = PaymentMode.Upi,
        }, null);

        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        Assert.Equal(1500m, s.OtherIncome);
        Assert.Equal(1500m, s.IncomeCash);
        Assert.Equal(8000m, s.Expenses);
        Assert.Equal(8000m, s.ExpenseOnline);
        Assert.Equal(0m, s.ExpenseCash);
    }

    [Fact]
    public async Task YesterdaysMoneyDoesNotLeakIntoTodaysSummary()
    {
        await CreditBillAsync();

        var yesterday = Today.AddDays(-1);
        var s = await Summary.GetAsync(_session.CompanyId, yesterday, yesterday);

        Assert.Equal(0m, s.Sales);
        Assert.Equal(0m, s.CashIn);

        // Outstanding is a live figure, not a period one, so it still shows.
        Assert.Equal(5000m, s.CustomerOutstanding);
    }

    // ═════════════════ 15. ONE SET OF RECORDS ═════════════════

    [Fact]
    public async Task TheSameBillIsVisibleFromBillingHistoryAndTheCustomerLedger()
    {
        var (invoice, customer) = await CreditBillAsync();

        var history = await _services.GetRequiredService<ISalesHistoryService>()
            .GetBillsAsync(_session.CompanyId, customer.Id);
        var fromHistory = Assert.Single(history);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, customer.Id);

        // The ledger carries both halves of the same bill: what it charged, and the part settled
        // at the till. Together they leave the 5,000 that is actually owed.
        var charge = Assert.Single(ledger!.Entries, e => e.InvoiceId == invoice.Id && e.Charged > 0m);
        var atTill = Assert.Single(ledger.Entries, e => e.InvoiceId == invoice.Id && e.Paid > 0m);

        Assert.Equal(invoice.InvoiceNumber, fromHistory.InvoiceNumber);
        Assert.Equal(invoice.GrandTotal, fromHistory.GrandTotal);
        Assert.Equal(invoice.GrandTotal, charge.Charged);
        Assert.Equal(invoice.PaidAmount, atTill.Paid);
        Assert.Equal(invoice.BalanceAmount, ledger.Outstanding);
        Assert.True(fromHistory.IsCredit);
    }

    [Fact]
    public async Task NoSupplierOrPayableConceptExistsInTheFinancialRecord()
    {
        await CreditBillAsync();
        var s = await Summary.GetAsync(_session.CompanyId, Today, Today);

        // The summary is built from these fields alone; there is nowhere for a payable to hide.
        var fields = typeof(FinancialSummary).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(fields, f =>
            f.Contains("Supplier", StringComparison.OrdinalIgnoreCase)
            || f.Contains("Payable", StringComparison.OrdinalIgnoreCase)
            || f.Contains("Purchase", StringComparison.OrdinalIgnoreCase));

        Assert.True(s.CustomerOutstanding > 0m);
    }

    private async Task<Party> FirstWholesaleCustomerAsync()
    {
        await using var db = await Factory.CreateDbContextAsync();
        return await db.Parties.FirstAsync(p =>
            p.CompanyId == _session.CompanyId && p.PriceTier == PriceTier.Wholesale);
    }
}
