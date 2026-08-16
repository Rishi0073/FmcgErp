using FmcgErp.Core.Billing;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Sales;

/// <summary>One line of the original bill, with how much of it can still come back.</summary>
public sealed record ReturnableLine(
    long InvoiceLineId,
    int? ProductId,
    string ProductName,
    string UomCode,
    decimal SoldQuantity,
    decimal AlreadyReturned,
    decimal UnitPrice)
{
    public decimal Returnable => SoldQuantity - AlreadyReturned;
    public bool CanReturn => Returnable > 0m;
}

/// <summary>The bill a return is being made against, and what is left to return on it.</summary>
public sealed record ReturnableBill(
    long InvoiceId,
    string InvoiceNumber,
    DateTime InvoiceDateUtc,
    int? CustomerId,
    string CustomerName,
    decimal GrandTotal,
    decimal BalanceAmount,
    IReadOnlyList<ReturnableLine> Lines)
{
    /// <summary>True while the customer still owes money on it, which decides where a return goes.</summary>
    public bool IsOnCredit => BalanceAmount > 0m;
}

/// <summary>What the cashier is sending back.</summary>
public sealed class ReturnEntry
{
    public long InvoiceId { get; set; }
    public List<ReturnItem> Items { get; set; } = new();
    public ReturnSettlement Settlement { get; set; } = ReturnSettlement.AgainstOutstanding;
    public string? Reason { get; set; }
}

public sealed record ReturnItem(long InvoiceLineId, decimal Quantity);

/// <summary>A return as it appears in history.</summary>
public sealed record ReturnRow(
    long Id,
    string ReturnNumber,
    string InvoiceNumber,
    string CustomerName,
    decimal ReturnAmount,
    ReturnSettlement Settlement,
    string? Reason,
    DateTime ReturnedAtUtc,
    string? UserName,
    int ItemCount)
{
    public string SettlementLabel => Settlement switch
    {
        ReturnSettlement.RefundCash => "Refunded in cash",
        ReturnSettlement.RefundOnline => "Refunded by UPI/bank",
        _ => "Taken off outstanding",
    };
}

public interface ISalesReturnService
{
    /// <summary>Finds bills a return could be made against — by number, customer or date.</summary>
    Task<IReadOnlyList<ReturnableBill>> SearchBillsAsync(
        int companyId, string? search, DateOnly? from, DateOnly? to,
        int take = 40, CancellationToken ct = default);

    Task<ReturnableBill?> GetBillAsync(int companyId, long invoiceId,
        CancellationToken ct = default);

    Task<SalesReturn> CreateAsync(int companyId, ReturnEntry entry, int? userId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ReturnRow>> GetReturnsAsync(
        int companyId, long? invoiceId, int take = 100, CancellationToken ct = default);

    Task<SalesReturn?> GetAsync(int companyId, long returnId, CancellationToken ct = default);
}

/// <summary>
/// Goods coming back over the counter.
///
/// This shop keeps no godown stock, so a return deliberately does not touch stock levels. It
/// affects the sales record, the customer's ledger where the bill was on credit, and the money
/// where it was not — nothing else.
/// </summary>
public class SalesReturnService : ISalesReturnService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly INumberSeriesService _numbers;

    public SalesReturnService(
        IDbContextFactory<AppDbContext> dbFactory, INumberSeriesService numbers)
    {
        _dbFactory = dbFactory;
        _numbers = numbers;
    }

    public async Task<IReadOnlyList<ReturnableBill>> SearchBillsAsync(
        int companyId, string? search, DateOnly? from, DateOnly? to,
        int take = 40, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId && i.Status == InvoiceStatus.Completed);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();

            // Bill number, customer, or a product that was on it — all three are how a cashier
            // actually remembers a sale.
            query = query.Where(i =>
                i.InvoiceNumber.Contains(text)
                || i.CustomerName.Contains(text)
                || i.Lines.Any(l => l.ProductName.Contains(text)));
        }

        if (from is DateOnly f)
        {
            var start = f.ToDateTime(TimeOnly.MinValue);
            query = query.Where(i => i.InvoiceDateUtc >= start);
        }

        if (to is DateOnly t)
        {
            var end = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
            query = query.Where(i => i.InvoiceDateUtc < end);
        }

        var ids = await query
            .OrderByDescending(i => i.InvoiceDateUtc)
            .Take(take)
            .Select(i => i.Id)
            .ToListAsync(ct);

        var bills = new List<ReturnableBill>();
        foreach (var id in ids)
        {
            var bill = await BuildAsync(db, companyId, id, ct);
            if (bill is not null) bills.Add(bill);
        }

        return bills;
    }

    public async Task<ReturnableBill?> GetBillAsync(int companyId, long invoiceId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await BuildAsync(db, companyId, invoiceId, ct);
    }

    private static async Task<ReturnableBill?> BuildAsync(
        AppDbContext db, int companyId, long invoiceId, CancellationToken ct)
    {
        var invoice = await db.SalesInvoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, ct);

        if (invoice is null) return null;

        // How much of each line has already gone back, so the same goods cannot be returned twice.
        var returned = await db.SalesReturnLines
            .AsNoTracking()
            .Where(l => db.SalesReturns.Any(r =>
                r.Id == l.SalesReturnId && r.SalesInvoiceId == invoiceId))
            .GroupBy(l => l.SalesInvoiceLineId)
            .Select(g => new { LineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.LineId, x => x.Quantity, ct);

        var lines = invoice.Lines
            .OrderBy(l => l.LineNumber)
            .Select(l => new ReturnableLine(
                l.Id,
                l.ProductId,
                l.DisplayName,
                l.UomCode,
                l.Quantity,
                returned.TryGetValue(l.Id, out var q) ? q : 0m,
                l.UnitPrice))
            .ToList();

        return new ReturnableBill(
            invoice.Id, invoice.InvoiceNumber, invoice.InvoiceDateUtc,
            invoice.CustomerId, invoice.CustomerName,
            invoice.GrandTotal, invoice.BalanceAmount, lines);
    }

    public async Task<SalesReturn> CreateAsync(int companyId, ReturnEntry entry, int? userId,
        CancellationToken ct = default)
    {
        var wanted = entry.Items.Where(i => i.Quantity > 0m).ToList();
        if (wanted.Count == 0)
            throw new InvalidOperationException("Choose at least one item to return.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var invoice = await db.SalesInvoices
            .Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == entry.InvoiceId && i.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That bill no longer exists.");

        // Re-checked inside the transaction: the screen's figures could be a minute old, and two
        // tills could be returning against the same bill.
        var already = await db.SalesReturnLines
            .Where(l => db.SalesReturns.Any(r =>
                r.Id == l.SalesReturnId && r.SalesInvoiceId == invoice.Id))
            .GroupBy(l => l.SalesInvoiceLineId)
            .Select(g => new { LineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.LineId, x => x.Quantity, ct);

        var salesReturn = new SalesReturn
        {
            CompanyId = companyId,
            ReturnNumber = await _numbers.NextAsync(db, companyId, "SalesReturn", DateTime.UtcNow, ct),
            SalesInvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            CustomerId = invoice.CustomerId,
            CustomerName = invoice.CustomerName,
            Settlement = entry.Settlement,
            Reason = entry.Reason?.Trim(),
            UserId = userId,
        };

        decimal total = 0m;

        foreach (var item in wanted)
        {
            var line = invoice.Lines.FirstOrDefault(l => l.Id == item.InvoiceLineId)
                ?? throw new InvalidOperationException("That item is not on this bill.");

            var returnedSoFar = already.TryGetValue(line.Id, out var q) ? q : 0m;
            var remaining = line.Quantity - returnedSoFar;

            if (item.Quantity > remaining)
            {
                throw new InvalidOperationException(
                    $"Return quantity exceeds remaining returnable quantity for " +
                    $"'{line.DisplayName}'. Sold {line.Quantity:0.###}, " +
                    $"already returned {returnedSoFar:0.###}, so at most {remaining:0.###} can come back.");
            }

            // Valued at the rate it was actually sold at, never today's price.
            var lineTotal = Money.Round(item.Quantity * line.UnitPrice);
            total += lineTotal;

            salesReturn.Lines.Add(new SalesReturnLine
            {
                SalesInvoiceLineId = line.Id,
                ProductId = line.ProductId,
                ProductName = line.DisplayName,
                ProductNameHindi = line.ProductNameHindi,
                ProductNameTamil = line.ProductNameTamil,
                UomCode = line.UomCode,
                Quantity = item.Quantity,
                UnitPrice = line.UnitPrice,
                LineTotal = lineTotal,
            });
        }

        salesReturn.ReturnAmount = Money.Round(total);

        // Against a bill still on credit the money comes off what is owed. Never below zero:
        // this system has no customer-advance concept, so an over-return would invent one.
        if (salesReturn.Settlement == ReturnSettlement.AgainstOutstanding
            && invoice.CustomerId is int customerId)
        {
            var customer = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == customerId && p.CompanyId == companyId, ct);
            if (customer is not null)
            {
                var reduction = Math.Min(salesReturn.ReturnAmount, customer.OutstandingBalance);
                customer.OutstandingBalance -= Math.Max(0m, reduction);
            }
        }

        db.SalesReturns.Add(salesReturn);
        await db.SaveChangesAsync(ct);

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            Action = "SalesReturn",
            EntityType = nameof(SalesReturn),
            EntityId = salesReturn.Id.ToString(),
            Details = $"{salesReturn.ReturnNumber} against {invoice.InvoiceNumber} " +
                      $"for {salesReturn.ReturnAmount:N2} ({salesReturn.Settlement})" +
                      (string.IsNullOrWhiteSpace(salesReturn.Reason)
                          ? "" : $": {salesReturn.Reason}"),
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return salesReturn;
    }

    public async Task<IReadOnlyList<ReturnRow>> GetReturnsAsync(
        int companyId, long? invoiceId, int take = 100, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.SalesReturns.AsNoTracking().Where(r => r.CompanyId == companyId);
        if (invoiceId is long id) query = query.Where(r => r.SalesInvoiceId == id);

        var rows = await query
            .OrderByDescending(r => r.ReturnedAtUtc)
            .Take(take)
            .Select(r => new
            {
                r.Id, r.ReturnNumber, r.InvoiceNumber, r.CustomerName, r.ReturnAmount,
                r.Settlement, r.Reason, r.ReturnedAtUtc,
                ItemCount = r.Lines.Count,
                UserName = db.Users.Where(u => u.Id == r.UserId && u.CompanyId == companyId)
                    .Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new ReturnRow(
                r.Id, r.ReturnNumber, r.InvoiceNumber, r.CustomerName, r.ReturnAmount,
                r.Settlement, r.Reason, r.ReturnedAtUtc, r.UserName, r.ItemCount))
            .ToList();
    }

    public async Task<SalesReturn?> GetAsync(int companyId, long returnId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.SalesReturns
            .AsNoTracking()
            .Include(r => r.Lines)
            .FirstOrDefaultAsync(r => r.Id == returnId && r.CompanyId == companyId, ct);
    }
}
