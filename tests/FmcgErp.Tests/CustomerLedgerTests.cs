// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings.
using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// A credit bill has to be findable afterwards: whose it was, what is still owed, and how the
/// balance got there.
/// </summary>
public class CustomerLedgerTests : IAsyncLifetime
{
    private const string LaysBarcode = "8901234500059"; // MRP 20, wholesale 17

    private string _dbFile = "";
    private ServiceProvider _services = null!;
    private SessionService _session = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-ledger-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalCodeService, InternalCodeService>();
        services.AddSingleton<IProductService, ProductService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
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

    private BillingViewModel CreateViewModel() => new(
        _services.GetRequiredService<IProductLookupService>(),
        _services.GetRequiredService<IPricingService>(),
        _services.GetRequiredService<IBillingService>(),
        new FakePrintService(),
        new FakeDialogService(),
        _session,
        new FakeAppSettings(),
        Factory);

    /// <summary>Bills 10 units to the seeded wholesale shop, tendering nothing.</summary>
    private async Task<(int PartyId, SalesInvoice Invoice)> CreditBillAsync(decimal cashPaid = 0m)
    {
        var vm = CreateViewModel();
        await vm.LoadAsync();

        var shop = vm.Customers.First(c => c.Type == PartyType.Customer);
        vm.ActiveTab!.Customer = shop;
        await vm.RepriceActiveTabAsync();

        var lays = (await _services.GetRequiredService<IProductLookupService>()
            .FindByBarcodeAsync(_session.CompanyId, _session.WarehouseId, LaysBarcode))!;
        vm.AddProduct(lays, 10m);

        var payments = cashPaid > 0m
            ? new[] { new BillDraftPayment { Mode = PaymentMode.Cash, Amount = cashPaid } }
            : Array.Empty<BillDraftPayment>();

        var invoice = await vm.CheckoutAsync(payments);
        return (shop.Id, invoice!);
    }

    // ───────────────────────── the customer is findable ─────────────────────────

    [Fact]
    public async Task ACreditBillShowsUpAgainstTheCustomer()
    {
        var (partyId, invoice) = await CreditBillAsync();

        var parties = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: true);
        var shop = Assert.Single(parties, p => p.Id == partyId);

        Assert.Equal(invoice.GrandTotal, shop.Outstanding);
        Assert.True(shop.HasDues);
    }

    [Fact]
    public async Task TheLedgerShowsTheBillAndARunningBalance()
    {
        var (partyId, invoice) = await CreditBillAsync();

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);
        Assert.NotNull(ledger);

        var bill = Assert.Single(ledger!.Entries, e => e.Kind == "Bill");
        Assert.Equal(invoice.InvoiceNumber, bill.Reference);
        Assert.Equal(invoice.GrandTotal, bill.Charged);
        Assert.Equal(invoice.GrandTotal, bill.Balance);
        Assert.Equal(invoice.Id, bill.InvoiceId);

        Assert.Equal(invoice.GrandTotal, ledger.TotalBilled);
        Assert.Equal(0m, ledger.TotalPaid);
        Assert.Equal(invoice.GrandTotal, ledger.Outstanding);
    }

    [Fact]
    public async Task APartPaidBillRecordsBothTheChargeAndWhatWasTendered()
    {
        var (partyId, invoice) = await CreditBillAsync(cashPaid: 70m);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);

        Assert.Equal(invoice.GrandTotal, ledger!.TotalBilled);
        Assert.Equal(70m, ledger.TotalPaid);
        Assert.Equal(invoice.GrandTotal - 70m, ledger.Outstanding);

        // The running balance after the last entry equals what is still owed.
        Assert.Equal(ledger.Outstanding, ledger.Entries[^1].Balance);
    }

    // ───────────────────────── collections ─────────────────────────

    [Fact]
    public async Task RecordingAPaymentClearsTheOutstanding()
    {
        var (partyId, invoice) = await CreditBillAsync();

        await Ledger.RecordPaymentAsync(
            _session.CompanyId, partyId, invoice.GrandTotal, PaymentMode.Cash,
            "UPI-8891", null, _session.User?.Id);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);

        Assert.Equal(0m, ledger!.Outstanding);
        Assert.Equal(0m, ledger.Entries[^1].Balance);

        var receipt = Assert.Single(ledger.Entries, e => e.Kind == "Receipt");
        Assert.Equal(invoice.GrandTotal, receipt.Paid);
    }

    [Fact]
    public async Task APartPaymentLeavesTheRestOwing()
    {
        var (partyId, invoice) = await CreditBillAsync();

        await Ledger.RecordPaymentAsync(
            _session.CompanyId, partyId, 100m, PaymentMode.Upi, null, null, null);

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);
        Assert.Equal(invoice.GrandTotal - 100m, ledger!.Outstanding);
    }

    [Fact]
    public async Task SeveralBillsSettleWithOneReceipt()
    {
        var (partyId, first) = await CreditBillAsync();
        var (_, second) = await CreditBillAsync();

        var owed = first.GrandTotal + second.GrandTotal;

        var ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);
        Assert.Equal(owed, ledger!.Outstanding);

        // One payment against the account, not against a particular bill.
        await Ledger.RecordPaymentAsync(
            _session.CompanyId, partyId, owed, PaymentMode.Cash, null, null, null);

        ledger = await Ledger.GetLedgerAsync(_session.CompanyId, partyId);
        Assert.Equal(0m, ledger!.Outstanding);
        Assert.Equal(2, ledger.Entries.Count(e => e.Kind == "Bill"));
    }

    [Fact]
    public async Task ThePaymentIsRecordedWithItsRunningBalance()
    {
        var (partyId, invoice) = await CreditBillAsync();

        var payment = await Ledger.RecordPaymentAsync(
            _session.CompanyId, partyId, 50m, PaymentMode.Cheque, "CHQ-114", null, null);

        Assert.Equal(50m, payment.Amount);
        Assert.Equal(PaymentMode.Cheque, payment.Mode);
        Assert.Equal("CHQ-114", payment.ReferenceNumber);
        Assert.Equal(invoice.GrandTotal - 50m, payment.BalanceAfter);
    }

    [Fact]
    public async Task AZeroOrNegativePaymentIsRefused()
    {
        var (partyId, _) = await CreditBillAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.RecordPaymentAsync(_session.CompanyId, partyId, 0m, PaymentMode.Cash,
                null, null, null));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ledger.RecordPaymentAsync(_session.CompanyId, partyId, -100m, PaymentMode.Cash,
                null, null, null));
    }

    // ───────────────────────── the list ─────────────────────────

    [Fact]
    public async Task TheListCanBeNarrowedToThoseWhoOwe()
    {
        await CreditBillAsync();

        var all = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: false);
        var owing = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: true);

        Assert.True(all.Count > owing.Count);
        Assert.All(owing, p => Assert.True(p.Outstanding > 0m));

        // Suppliers are not customers and never appear here.
        Assert.DoesNotContain(all, p => p.Type == PartyType.Supplier);
    }

    [Fact]
    public async Task TheListIsSortedByWhoOwesMost()
    {
        await CreditBillAsync();

        var parties = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: false);
        var amounts = parties.Select(p => p.Outstanding).ToList();

        Assert.Equal(amounts.OrderByDescending(a => a).ToList(), amounts);
    }

    [Fact]
    public async Task CustomersCanBeFoundByNameOrMobile()
    {
        var byName = await Ledger.GetPartiesAsync(_session.CompanyId, "Ganesh", false);
        Assert.Single(byName);

        var byMobile = await Ledger.GetPartiesAsync(_session.CompanyId, "9820011223", false);
        Assert.Single(byMobile);
    }

    [Fact]
    public async Task GoingOverTheCreditLimitIsFlagged()
    {
        await using var db = await Factory.CreateDbContextAsync();
        var shop = await db.Parties.FirstAsync(p => p.Type == PartyType.Customer);
        shop.CreditLimit = 100m;
        await db.SaveChangesAsync();

        await CreditBillAsync();

        var parties = await Ledger.GetPartiesAsync(_session.CompanyId, null, duesOnly: true);
        var updated = parties.Single(p => p.Id == shop.Id);

        Assert.True(updated.Outstanding > 100m);
        Assert.True(updated.IsOverLimit);
    }

    [Fact]
    public async Task TheViewModelLoadsTheListAndTheSelectedLedger()
    {
        var (partyId, invoice) = await CreditBillAsync();

        // Deliberately not filtered to dues: clearing the balance would otherwise drop the
        // customer off the list mid-test, which is correct behaviour but not what is under test.
        var vm = new CustomersViewModel(Ledger, _session, new FakeDialogService());
        await vm.LoadAsync();
        vm.SelectedParty = vm.Parties.First(p => p.Id == partyId);

        Assert.NotEmpty(vm.Parties);
        Assert.Equal(partyId, vm.SelectedParty!.Id);
        Assert.Equal(invoice.GrandTotal, vm.SelectedOutstanding);
        Assert.Equal(invoice.GrandTotal, vm.SelectedBilled);
        Assert.True(vm.SelectedHasDues);
        Assert.NotEmpty(vm.Entries);

        // Recording a collection refreshes the list without losing the selection.
        Assert.True(await vm.RecordPaymentAsync(
            invoice.GrandTotal, PaymentMode.Cash, null, null));

        Assert.Equal(partyId, vm.SelectedParty!.Id);
        Assert.Equal(0m, vm.SelectedOutstanding);
        Assert.False(vm.SelectedHasDues);
    }
}
