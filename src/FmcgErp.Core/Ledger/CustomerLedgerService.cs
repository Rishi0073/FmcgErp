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

public interface ICustomerLedgerService
{
    Task<IReadOnlyList<LedgerParty>> GetPartiesAsync(
        int companyId, string? search, bool duesOnly, CancellationToken ct = default);

    Task<LedgerSummary?> GetLedgerAsync(int companyId, int partyId, CancellationToken ct = default);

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

        var party = await db.Parties
            .AsNoTracking()
            .Where(p => p.Id == partyId && p.CompanyId == companyId)
            .Select(p => new LedgerParty(
                p.Id, p.Name, p.Mobile, p.Type, p.PriceTier,
                p.OutstandingBalance, p.CreditLimit, null))
            .FirstOrDefaultAsync(ct);

        if (party is null) return null;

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
