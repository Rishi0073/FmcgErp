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
    /// Saves edits. Changing the opening balance moves the live balance by the same amount, so
    /// correcting a mistyped carry-forward does not silently lose or invent money.
    /// </summary>
    Task UpdateAsync(int companyId, int partyId, CustomerDetails details,
        CancellationToken ct = default);

    /// <summary>Records a collection and reduces the party's outstanding balance.</summary>
    Task<PartyPayment> RecordPaymentAsync(
        int companyId, int partyId, decimal amount, PaymentMode mode,
        string? reference, string? notes, int? userId, CancellationToken ct = default);
}

public class CustomerLedgerService : ICustomerLedgerService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public CustomerLedgerService(IDbContextFactory<AppDbContext> dbFactory) =>
        _dbFactory = dbFactory;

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
}
