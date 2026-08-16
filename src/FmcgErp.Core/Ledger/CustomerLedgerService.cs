using FmcgErp.Core.Billing;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Ledger;

/// <summary>A party as it appears in the customers list.</summary>
public sealed record LedgerParty(
    int Id,
    string Name,
    string? Mobile,
    PartyType Type,
    PriceTier PriceTier,
    decimal Outstanding,
    decimal CreditLimit,
    DateTime? LastActivityUtc)
{
    public bool IsOverLimit => CreditLimit > 0m && Outstanding > CreditLimit;
    public bool HasDues => Outstanding > 0m;
}

/// <summary>
/// One line of a party's account. Bills add to what they owe, receipts reduce it, and
/// <see cref="Balance"/> is the running total after that line.
/// </summary>
public sealed record LedgerEntry(
    DateTime AtUtc,
    string Kind,
    string Reference,
    decimal Charged,
    decimal Paid,
    decimal Balance,
    string? Detail,
    long? InvoiceId);

public sealed record LedgerSummary(
    LedgerParty Party,
    IReadOnlyList<LedgerEntry> Entries,
    decimal TotalBilled,
    decimal TotalPaid,
    decimal Outstanding);

/// <summary>What the owner types when adding or editing a customer.</summary>
public sealed class CustomerDetails
{
    public string Name { get; set; } = "";
    public string? Mobile { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public PartyType Type { get; set; } = PartyType.Customer;
    public PriceTier PriceTier { get; set; } = PriceTier.Retail;
    public decimal CreditLimit { get; set; }

    /// <summary>
    /// Dues the shop already owed before this software existed. Carried into the balance so the
    /// figure on screen is what they actually owe, not just what has been billed here.
    /// </summary>
    public decimal OpeningBalance { get; set; }

    public string? RouteName { get; set; }
}

public interface ICustomerLedgerService
{
    Task<IReadOnlyList<LedgerParty>> GetPartiesAsync(
        int companyId, string? search, bool duesOnly, CancellationToken ct = default);

    Task<LedgerSummary?> GetLedgerAsync(int companyId, int partyId, CancellationToken ct = default);

    Task<Party?> GetPartyAsync(int companyId, int partyId, CancellationToken ct = default);

    /// <summary>Current outstanding for one party, for the badge on the billing screen.</summary>
    Task<decimal> GetOutstandingAsync(int companyId, int partyId, CancellationToken ct = default);

    Task<Party> CreateAsync(int companyId, CustomerDetails details, CancellationToken ct = default);

    /// <summary>
    /// Customers who look like the one being typed — same mobile, or a name close enough to be
    /// the same shop. Never blocks: two genuinely different shops can share a name.
    /// </summary>
    Task<IReadOnlyList<LedgerParty>> FindSimilarAsync(
        int companyId, string name, string? mobile, CancellationToken ct = default);

    /// <summary>
    /// Saves edits. Changing the opening balance moves the live balance by the same amount, so
    /// correcting a mistyped carry-forward does not silently lose or invent money.
    /// </summary>
    Task UpdateAsync(int companyId, int partyId, CustomerDetails details,
        CancellationToken ct = default);

    /// <summary>Records a collection and reduces the party's outstanding balance.</summary>
    Task<PartyPayment> RecordPaymentAsync(
        int companyId, int partyId, decimal amount, PaymentMode mode,
        string? reference, string? notes, int? userId, CancellationToken ct = default);

    /// <summary>
    /// Records a receipt that may be part cash and part UPI, optionally settling named bills.
    /// Returns the saved receipt, numbered.
    /// </summary>
    Task<PartyPayment> RecordReceiptAsync(
        int companyId, int partyId, ReceiptEntry entry, int? userId,
        CancellationToken ct = default);

    /// <summary>The customer's unpaid and part-paid bills, oldest first.</summary>
    Task<IReadOnlyList<OpenBill>> GetOpenBillsAsync(
        int companyId, int partyId, CancellationToken ct = default);

    /// <summary>Receipts taken from a customer, newest first. Includes reversed ones.</summary>
    Task<IReadOnlyList<ReceiptRow>> GetReceiptsAsync(
        int companyId, int? partyId, int take = 100, CancellationToken ct = default);

    /// <summary>
    /// Puts a receipt back: the customer owes the money again and both the original and the
    /// reversal stay on the record. Nothing is deleted.
    /// </summary>
    Task ReverseReceiptAsync(
        int companyId, long paymentId, string reason, int? userId, CancellationToken ct = default);
}

/// <summary>What the cashier entered on the Receive Payment screen.</summary>
public sealed class ReceiptEntry
{
    public decimal Cash { get; set; }
    public decimal Online { get; set; }

    /// <summary>UTR or cheque reference for the online portion.</summary>
    public string? Reference { get; set; }
    public string? Notes { get; set; }

    /// <summary>Bills this receipt settles. Empty means it goes against the balance as a whole.</summary>
    public List<BillAllocation> Allocations { get; set; } = new();

    public decimal Total => Cash + Online;
}

public sealed record BillAllocation(long InvoiceId, decimal Amount);

/// <summary>A bill with money still outstanding on it.</summary>
public sealed record OpenBill(
    long InvoiceId,
    string InvoiceNumber,
    DateTime InvoiceDateUtc,
    decimal GrandTotal,
    decimal Outstanding);

/// <summary>A receipt as it appears in history.</summary>
public sealed record ReceiptRow(
    long Id,
    string ReceiptNumber,
    int PartyId,
    string PartyName,
    DateTime PaidAtUtc,
    decimal Cash,
    decimal Online,
    decimal Amount,
    string? Reference,
    bool IsReversed,
    string? ReversalReason,
    string? UserName)
{
    public string Tenders => (Cash > 0m, Online > 0m) switch
    {
        (true, true) => $"Cash {Cash:N2} · UPI {Online:N2}",
        (true, false) => $"Cash {Cash:N2}",
        (false, true) => $"UPI {Online:N2}",
        _ => "—",
    };
}

public class CustomerLedgerService : ICustomerLedgerService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly INumberSeriesService _numbers;

    public CustomerLedgerService(
        IDbContextFactory<AppDbContext> dbFactory, INumberSeriesService numbers)
    {
        _dbFactory = dbFactory;
        _numbers = numbers;
    }

    public async Task<IReadOnlyList<LedgerParty>> GetPartiesAsync(
        int companyId, string? search, bool duesOnly, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.Parties
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.Type != PartyType.Supplier);

        if (duesOnly) query = query.Where(p => p.OutstandingBalance > 0m);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            query = query.Where(p => p.Name.Contains(text)
                                     || (p.Mobile != null && p.Mobile.Contains(text)));
        }

        return await query
            // Whoever owes the most comes first: that is the list the owner actually works from.
            .OrderByDescending(p => p.OutstandingBalance)
            .ThenBy(p => p.Name)
            .Select(p => new LedgerParty(
                p.Id,
                p.Name,
                p.Mobile,
                p.Type,
                p.PriceTier,
                p.OutstandingBalance,
                p.CreditLimit,
                db.SalesInvoices
                    .Where(i => i.CustomerId == p.Id)
                    .Max(i => (DateTime?)i.InvoiceDateUtc)))
            .ToListAsync(ct);
    }

    public async Task<LedgerSummary?> GetLedgerAsync(
        int companyId, int partyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var header = await db.Parties
            .AsNoTracking()
            .Where(p => p.Id == partyId && p.CompanyId == companyId)
            .Select(p => new
            {
                Party = new LedgerParty(
                    p.Id, p.Name, p.Mobile, p.Type, p.PriceTier,
                    p.OutstandingBalance, p.CreditLimit, null),
                p.OpeningBalance,
                p.CreatedAtUtc,
            })
            .FirstOrDefaultAsync(ct);

        if (header is null) return null;

        var party = header.Party;

        var bills = await db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId && i.CustomerId == partyId
                        && i.Status == InvoiceStatus.Completed)
            .Select(i => new
            {
                i.Id,
                i.InvoiceDateUtc,
                i.InvoiceNumber,
                i.GrandTotal,
                i.PaidAmount,
                i.BalanceAmount,
                Items = i.Lines.Count,
            })
            .ToListAsync(ct);

        var receipts = await db.PartyPayments
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.PartyId == partyId)
            .Select(p => new { p.PaidAtUtc, p.Amount, p.Mode, p.ReferenceNumber, p.Notes })
            .ToListAsync(ct);

        // A bill charges its full value; whatever was tendered at the till is a payment on the
        // same day. That keeps the running balance honest for part-paid bills.
        var rows = new List<(DateTime At, string Kind, string Reference, decimal Charged,
            decimal Paid, string? Detail, long? InvoiceId)>();

        // Dues carried in from before the software open the account, dated so they always sort
        // first — otherwise the running balance would not reconcile to what is owed today.
        if (header.OpeningBalance != 0m)
        {
            rows.Add((
                header.CreatedAtUtc.AddSeconds(-1),
                "Opening balance",
                "Brought forward",
                header.OpeningBalance > 0m ? header.OpeningBalance : 0m,
                header.OpeningBalance < 0m ? -header.OpeningBalance : 0m,
                "Pending before this software",
                null));
        }

        foreach (var bill in bills)
        {
            rows.Add((bill.InvoiceDateUtc, "Bill", bill.InvoiceNumber, bill.GrandTotal, 0m,
                $"{bill.Items} item(s)", bill.Id));

            if (bill.PaidAmount > 0m)
            {
                rows.Add((bill.InvoiceDateUtc.AddSeconds(1), "Paid at till", bill.InvoiceNumber,
                    0m, bill.PaidAmount, null, bill.Id));
            }
        }

        foreach (var receipt in receipts)
        {
            var detail = string.IsNullOrWhiteSpace(receipt.ReferenceNumber)
                ? receipt.Notes
                : $"{receipt.Mode} · {receipt.ReferenceNumber}";

            rows.Add((receipt.PaidAtUtc, "Receipt", receipt.Mode.ToString(), 0m, receipt.Amount,
                detail, null));
        }

        var entries = new List<LedgerEntry>();
        var balance = 0m;

        foreach (var row in rows.OrderBy(r => r.At))
        {
            balance += row.Charged - row.Paid;
            entries.Add(new LedgerEntry(
                row.At, row.Kind, row.Reference, row.Charged, row.Paid, balance,
                row.Detail, row.InvoiceId));
        }

        return new LedgerSummary(
            party,
            entries,
            rows.Sum(r => r.Charged),
            rows.Sum(r => r.Paid),
            party.Outstanding);
    }

    public async Task<Party?> GetPartyAsync(
        int companyId, int partyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Parties
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct);
    }

    public async Task<decimal> GetOutstandingAsync(
        int companyId, int partyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Parties
            .Where(p => p.Id == partyId && p.CompanyId == companyId)
            .Select(p => p.OutstandingBalance)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Party> CreateAsync(
        int companyId, CustomerDetails details, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(details.Name))
            throw new InvalidOperationException("Give the customer a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var party = new Party
        {
            CompanyId = companyId,
            Type = details.Type,
            Name = details.Name.Trim(),
            Mobile = details.Mobile?.Trim(),
            Address = details.Address,
            City = details.City,
            PriceTier = details.PriceTier,
            CreditLimit = details.CreditLimit,
            RouteName = details.RouteName,
            OpeningBalance = details.OpeningBalance,

            // What they already owed is what they owe on day one.
            OutstandingBalance = details.OpeningBalance,
        };

        db.Parties.Add(party);
        await db.SaveChangesAsync(ct);

        return party;
    }

    public async Task UpdateAsync(
        int companyId, int partyId, CustomerDetails details, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(details.Name))
            throw new InvalidOperationException("Give the customer a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var party = await db.Parties
            .FirstOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That customer no longer exists.");

        party.Name = details.Name.Trim();
        party.Mobile = details.Mobile?.Trim();
        party.Address = details.Address;
        party.City = details.City;
        party.Type = details.Type;
        party.PriceTier = details.PriceTier;
        party.CreditLimit = details.CreditLimit;
        party.RouteName = details.RouteName;

        // Correcting a mistyped carry-forward moves the live balance by the difference, so the
        // bills and receipts recorded since are left exactly as they were.
        var delta = details.OpeningBalance - party.OpeningBalance;
        if (delta != 0m)
        {
            party.OpeningBalance = details.OpeningBalance;
            party.OutstandingBalance += delta;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<PartyPayment> RecordPaymentAsync(
        int companyId, int partyId, decimal amount, PaymentMode mode,
        string? reference, string? notes, int? userId, CancellationToken ct = default)
    {
        if (amount <= 0m)
            throw new InvalidOperationException("Enter an amount greater than zero.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var party = await db.Parties
            .FirstOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That customer no longer exists.");

        party.OutstandingBalance -= amount;

        var payment = new PartyPayment
        {
            CompanyId = companyId,
            PartyId = partyId,
            Amount = amount,
            Mode = mode,
            ReferenceNumber = reference,
            Notes = notes,
            BalanceAfter = party.OutstandingBalance,
            UserId = userId,
        };

        db.PartyPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return payment;
    }

    public async Task<IReadOnlyList<LedgerParty>> FindSimilarAsync(
        int companyId, string name, string? mobile, CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        mobile = mobile?.Trim();

        if (name.Length == 0 && string.IsNullOrEmpty(mobile))
            return Array.Empty<LedgerParty>();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var key = name.ToUpperInvariant();

        var matches = await db.Parties
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.IsActive
                        && p.Type != PartyType.Supplier
                        && ((mobile != null && mobile != "" && p.Mobile == mobile)
                            // Either name containing the other: "ABC" finds "ABC Stores", and
                            // typing the full "ABC Stores" still finds a stored "ABC".
                            || (name.Length >= 3
                                && (p.Name.ToUpper().Contains(key)
                                    || key.Contains(p.Name.ToUpper())))))
            .OrderBy(p => p.Name)
            .Take(5)
            .Select(p => new LedgerParty(
                p.Id, p.Name, p.Mobile, p.Type, p.PriceTier,
                p.OutstandingBalance, p.CreditLimit, null))
            .ToListAsync(ct);

        return matches;
    }

    public async Task<PartyPayment> RecordReceiptAsync(
        int companyId, int partyId, ReceiptEntry entry, int? userId,
        CancellationToken ct = default)
    {
        if (entry.Cash < 0m || entry.Online < 0m)
            throw new InvalidOperationException("An amount cannot be negative.");

        if (entry.Total <= 0m)
            throw new InvalidOperationException("Enter an amount greater than zero.");

        var allocated = entry.Allocations.Sum(a => a.Amount);
        if (allocated > entry.Total)
        {
            throw new InvalidOperationException(
                $"{allocated:N2} has been put against bills but only {entry.Total:N2} was received.");
        }

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var party = await db.Parties
            .FirstOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That customer no longer exists.");

        party.OutstandingBalance -= entry.Total;

        var now = DateTime.UtcNow;
        var payment = new PartyPayment
        {
            CompanyId = companyId,
            PartyId = partyId,
            ReceiptNumber = await _numbers.NextAsync(db, companyId, "Receipt", now, ct),
            Amount = entry.Total,
            CashAmount = entry.Cash,
            OnlineAmount = entry.Online,
            // Only meaningful for a single-tender receipt; the split columns carry the truth.
            Mode = entry.Cash > 0m ? PaymentMode.Cash : PaymentMode.Upi,
            ReferenceNumber = entry.Reference,
            Notes = entry.Notes,
            BalanceAfter = party.OutstandingBalance,
            UserId = userId,
            PaidAtUtc = now,
        };

        foreach (var allocation in entry.Allocations.Where(a => a.Amount > 0m))
        {
            payment.Allocations.Add(new PaymentAllocation
            {
                SalesInvoiceId = allocation.InvoiceId,
                Amount = allocation.Amount,
            });
        }

        db.PartyPayments.Add(payment);
        await db.SaveChangesAsync(ct);

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            Action = "CustomerPaymentReceived",
            EntityType = nameof(PartyPayment),
            EntityId = payment.Id.ToString(),
            Details = $"{payment.ReceiptNumber} from {party.Name}: " +
                      $"cash {entry.Cash:N2}, online {entry.Online:N2}, " +
                      $"balance now {party.OutstandingBalance:N2}",
            AtUtc = now,
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return payment;
    }

    public async Task<IReadOnlyList<OpenBill>> GetOpenBillsAsync(
        int companyId, int partyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // What the bill itself still shows as unpaid, less anything a later receipt was
        // explicitly put against it.
        var rows = await db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId
                        && i.CustomerId == partyId
                        && i.Status != InvoiceStatus.Cancelled
                        && i.BalanceAmount > 0m)
            .OrderBy(i => i.InvoiceDateUtc)
            .Select(i => new
            {
                i.Id,
                i.InvoiceNumber,
                i.InvoiceDateUtc,
                i.GrandTotal,
                i.BalanceAmount,
                Settled = db.PaymentAllocations
                    .Where(a => a.SalesInvoiceId == i.Id && !a.Payment!.IsReversed)
                    .Sum(a => (decimal?)a.Amount) ?? 0m,
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new OpenBill(
                r.Id, r.InvoiceNumber, r.InvoiceDateUtc, r.GrandTotal,
                r.BalanceAmount - r.Settled))
            .Where(b => b.Outstanding > 0m)
            .ToList();
    }

    public async Task<IReadOnlyList<ReceiptRow>> GetReceiptsAsync(
        int companyId, int? partyId, int take = 100, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.PartyPayments
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId);

        if (partyId is int id) query = query.Where(p => p.PartyId == id);

        var rows = await query
            .OrderByDescending(p => p.PaidAtUtc)
            .Take(take)
            .Select(p => new
            {
                p.Id,
                p.ReceiptNumber,
                p.PartyId,
                PartyName = p.Party!.Name,
                p.PaidAtUtc,
                p.CashAmount,
                p.OnlineAmount,
                p.Amount,
                p.ReferenceNumber,
                p.IsReversed,
                p.ReversalReason,
                UserName = db.Users.Where(u => u.Id == p.UserId && u.CompanyId == companyId)
                    .Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new ReceiptRow(
                r.Id, r.ReceiptNumber, r.PartyId, r.PartyName, r.PaidAtUtc,
                r.CashAmount, r.OnlineAmount, r.Amount, r.ReferenceNumber,
                r.IsReversed, r.ReversalReason, r.UserName))
            .ToList();
    }

    public async Task ReverseReceiptAsync(
        int companyId, long paymentId, string reason, int? userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("Give a reason for reversing the receipt.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var payment = await db.PartyPayments
            .FirstOrDefaultAsync(p => p.Id == paymentId && p.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That receipt no longer exists.");

        if (payment.IsReversed)
            throw new InvalidOperationException("That receipt has already been reversed.");

        var party = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == payment.PartyId && p.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That customer no longer exists.");

        // The money goes back onto what they owe. The receipt itself stays exactly as it was.
        party.OutstandingBalance += payment.Amount;

        payment.IsReversed = true;
        payment.ReversedAtUtc = DateTime.UtcNow;
        payment.ReversalReason = reason.Trim();
        payment.ReversedByUserId = userId;

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            Action = "CustomerPaymentReversed",
            EntityType = nameof(PartyPayment),
            EntityId = payment.Id.ToString(),
            Details = $"{payment.ReceiptNumber} for {payment.Amount:N2} reversed: {reason.Trim()}. " +
                      $"Balance now {party.OutstandingBalance:N2}",
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
