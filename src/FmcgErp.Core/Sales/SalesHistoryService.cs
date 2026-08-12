using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Sales;

/// <summary>What a particular customer last paid for a particular item.</summary>
public sealed record LastSoldPrice(decimal UnitPrice, decimal Quantity, DateTime SoldAtUtc);

/// <summary>A past bill, for history lists and the repeat action.</summary>
public sealed record PastBill(
    long Id,
    string InvoiceNumber,
    DateTime InvoiceDateUtc,
    string CustomerName,
    int? CustomerId,
    decimal GrandTotal,
    decimal BalanceAmount,
    int ItemCount,
    InvoiceStatus Status)
{
    public bool IsCredit => BalanceAmount > 0m;
}

/// <summary>One line lifted off a past bill, ready to be re-priced onto a new one.</summary>
public sealed record RepeatLine(
    int? ProductId, string Name, decimal Quantity, decimal PreviousUnitPrice, bool IsQuickSale);

/// <summary>
/// A day's takings, with the tenders kept strictly apart. Cash in the drawer and money that
/// arrived by UPI are different questions, and adding them together hides both.
/// </summary>
public sealed record DayClosing(
    DateOnly Date,
    int BillCount,
    decimal TotalSales,
    decimal Cash,
    decimal Online,
    decimal Credit,
    int CancelledBills,
    decimal CollectionsCash,
    decimal CollectionsOnline)
{
    /// <summary>Cash actually taken today, including money collected against old dues.</summary>
    public decimal CashInHand => Cash + CollectionsCash;
    public decimal OnlineReceived => Online + CollectionsOnline;
    public decimal Received => CashInHand + OnlineReceived;
}

public interface ISalesHistoryService
{
    Task<LastSoldPrice?> GetLastSoldPriceAsync(
        int companyId, int customerId, int productId, CancellationToken ct = default);

    Task<IReadOnlyList<PastBill>> GetBillsAsync(
        int companyId, int? customerId, int take = 50, CancellationToken ct = default);

    Task<IReadOnlyList<RepeatLine>> GetLinesForRepeatAsync(
        long invoiceId, CancellationToken ct = default);

    Task<DayClosing> GetDayClosingAsync(
        int companyId, DateOnly date, CancellationToken ct = default);

    /// <summary>
    /// What this customer has bought before, newest first. Includes Quick and Direct Sale lines,
    /// which are as much a part of what they were charged as anything from the catalogue.
    /// </summary>
    Task<IReadOnlyList<PurchaseLine>> GetCustomerPurchasesAsync(
        int companyId, int customerId, int take = 60, CancellationToken ct = default);

    /// <summary>
    /// Every price this product actually sold at, read from completed bills. Never derived from
    /// the product's current prices — a bill records what was charged that day and stays that way.
    /// </summary>
    Task<IReadOnlyList<PriceHistoryEntry>> GetPriceHistoryAsync(
        int companyId, int productId, int take = 60, CancellationToken ct = default);
}

/// <summary>One past purchase line, for the customer history panel.</summary>
public sealed record PurchaseLine(
    DateTime SoldAtUtc,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    string InvoiceNumber,
    int? ProductId);

/// <summary>One past sale of a product, for the price history popup.</summary>
public sealed record PriceHistoryEntry(
    DateTime SoldAtUtc,
    string CustomerName,
    decimal UnitPrice,
    decimal Quantity,
    string InvoiceNumber);

public class SalesHistoryService : ISalesHistoryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public SalesHistoryService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    /// <summary>
    /// The rate this customer last actually paid, which is what they will remember and quote
    /// back. Shown to the cashier only — it never reaches the printed bill.
    /// </summary>
    public async Task<LastSoldPrice?> GetLastSoldPriceAsync(
        int companyId, int customerId, int productId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.SalesInvoiceLines
            .AsNoTracking()
            .Where(l => l.ProductId == productId
                        && l.Invoice!.CompanyId == companyId
                        && l.Invoice.CustomerId == customerId
                        && l.Invoice.Status == InvoiceStatus.Completed)
            .OrderByDescending(l => l.Invoice!.InvoiceDateUtc)
            .Select(l => new LastSoldPrice(
                l.UnitPrice, l.Quantity, l.Invoice!.InvoiceDateUtc))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<PurchaseLine>> GetCustomerPurchasesAsync(
        int companyId, int customerId, int take = 60, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.SalesInvoiceLines
            .AsNoTracking()
            .Where(l => l.Invoice!.CompanyId == companyId
                        && l.Invoice.CustomerId == customerId
                        && l.Invoice.Status == InvoiceStatus.Completed)
            .OrderByDescending(l => l.Invoice!.InvoiceDateUtc)
            .ThenByDescending(l => l.Id)
            .Take(take)
            .Select(l => new PurchaseLine(
                l.Invoice!.InvoiceDateUtc,
                l.ProductName,
                l.Quantity,
                l.UnitPrice,
                l.LineTotal,
                l.Invoice.InvoiceNumber,
                l.ProductId))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PriceHistoryEntry>> GetPriceHistoryAsync(
        int companyId, int productId, int take = 60, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // Read straight off the invoice lines: those hold the rate actually charged on the day,
        // and stay that way however the product is repriced afterwards.
        return await db.SalesInvoiceLines
            .AsNoTracking()
            .Where(l => l.ProductId == productId
                        && l.Invoice!.CompanyId == companyId
                        && l.Invoice.Status == InvoiceStatus.Completed)
            .OrderByDescending(l => l.Invoice!.InvoiceDateUtc)
            .ThenByDescending(l => l.Id)
            .Take(take)
            .Select(l => new PriceHistoryEntry(
                l.Invoice!.InvoiceDateUtc,
                l.Invoice.CustomerName ?? "Cash Customer",
                l.UnitPrice,
                l.Quantity,
                l.Invoice.InvoiceNumber))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PastBill>> GetBillsAsync(
        int companyId, int? customerId, int take = 50, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId);

        if (customerId is int id) query = query.Where(i => i.CustomerId == id);

        return await query
            .OrderByDescending(i => i.InvoiceDateUtc)
            .Take(take)
            .Select(i => new PastBill(
                i.Id,
                i.InvoiceNumber,
                i.InvoiceDateUtc,
                i.CustomerName,
                i.CustomerId,
                i.GrandTotal,
                i.BalanceAmount,
                i.Lines.Count,
                i.Status))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Reads a past bill's items so they can be put on a new one. Only the item and quantity
    /// travel — the rate is deliberately left behind so the new bill picks up today's price.
    /// </summary>
    public async Task<IReadOnlyList<RepeatLine>> GetLinesForRepeatAsync(
        long invoiceId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.SalesInvoiceLines
            .AsNoTracking()
            .Where(l => l.SalesInvoiceId == invoiceId)
            .OrderBy(l => l.LineNumber)
            .Select(l => new RepeatLine(
                l.ProductId, l.ProductName, l.Quantity, l.UnitPrice, l.IsQuickSale))
            .ToListAsync(ct);
    }

    public async Task<DayClosing> GetDayClosingAsync(
        int companyId, DateOnly date, CancellationToken ct = default)
    {
        // The shopkeeper's day is a local one; the rows are stored in UTC.
        var start = date.ToDateTime(TimeOnly.MinValue).ToUniversalTime();
        var end = date.AddDays(1).ToDateTime(TimeOnly.MinValue).ToUniversalTime();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var bills = db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId
                        && i.InvoiceDateUtc >= start && i.InvoiceDateUtc < end);

        var completed = bills.Where(i => i.Status == InvoiceStatus.Completed);

        var billCount = await completed.CountAsync(ct);
        var totalSales = await completed.SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0m;

        // What went on the ledger rather than into the till.
        var credit = await completed.SumAsync(i => (decimal?)i.BalanceAmount, ct) ?? 0m;

        var cancelled = await bills.CountAsync(i => i.Status == InvoiceStatus.Cancelled, ct);

        var tenders = await db.SalesPayments
            .AsNoTracking()
            .Where(p => p.Invoice!.CompanyId == companyId
                        && p.Invoice.InvoiceDateUtc >= start && p.Invoice.InvoiceDateUtc < end
                        && p.Invoice.Status == InvoiceStatus.Completed)
            .GroupBy(p => p.Mode)
            .Select(g => new { Mode = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToListAsync(ct);

        // Money collected today against older bills is real cash in the drawer, but it is not
        // today's sales — so it is reported separately rather than folded into the total.
        var collections = await db.PartyPayments
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.PaidAtUtc >= start && p.PaidAtUtc < end)
            .GroupBy(p => p.Mode)
            .Select(g => new { Mode = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToListAsync(ct);

        decimal Sum(IEnumerable<dynamic> rows, params PaymentMode[] modes) =>
            rows.Where(r => modes.Contains((PaymentMode)r.Mode))
                .Aggregate(0m, (total, r) => total + (decimal)r.Amount);

        return new DayClosing(
            Date: date,
            BillCount: billCount,
            TotalSales: totalSales,
            Cash: Sum(tenders, PaymentMode.Cash),
            Online: Sum(tenders, PaymentMode.Upi, PaymentMode.BankTransfer),
            Credit: credit,
            CancelledBills: cancelled,
            CollectionsCash: Sum(collections, PaymentMode.Cash),
            CollectionsOnline: Sum(collections, PaymentMode.Upi, PaymentMode.BankTransfer,
                PaymentMode.Cheque));
    }
}
