using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Finance;

/// <summary>
/// The shop's money over a period, built only from recorded transactions.
///
/// Two rules run through the whole record. Cash and bank are never added together — the drawer
/// and the bank account are different questions and one total hides both. And credit is not
/// money: a bill sold on account counts towards sales and towards what customers owe, never
/// towards anything received.
/// </summary>
public sealed record FinancialSummary(
    DateOnly From,
    DateOnly To,

    // ── sales ──
    decimal Sales,
    int BillCount,
    int CancelledBills,
    decimal SoldForCash,
    decimal SoldForOnline,
    decimal SoldOnCredit,
    decimal Returns,

    // ── customers ──
    decimal CustomerOutstanding,
    decimal CollectedCash,
    decimal CollectedOnline,

    // ── shop's own money ──
    decimal IncomeCash,
    decimal IncomeOnline,
    decimal ExpenseCash,
    decimal ExpenseOnline)
{
    public decimal CustomerPaymentsReceived => CollectedCash + CollectedOnline;
    public decimal OtherIncome => IncomeCash + IncomeOnline;
    public decimal Expenses => ExpenseCash + ExpenseOnline;

    /// <summary>Cash actually taken in, less cash actually paid out. Never mixed with bank.</summary>
    public decimal CashIn => SoldForCash + CollectedCash + IncomeCash;
    public decimal CashOut => ExpenseCash;
    public decimal CashMovement => CashIn - CashOut;

    public decimal BankIn => SoldForOnline + CollectedOnline + IncomeOnline;
    public decimal BankOut => ExpenseOnline;
    public decimal BankMovement => BankIn - BankOut;

    /// <summary>Everything that actually arrived, by either route. Excludes credit.</summary>
    public decimal TotalReceived => CashIn + BankIn;
    public decimal TotalPaidOut => CashOut + BankOut;
    public decimal NetMovement => TotalReceived - TotalPaidOut;
}

public interface IFinancialSummaryService
{
    Task<FinancialSummary> GetAsync(int companyId, DateOnly from, DateOnly to,
        CancellationToken ct = default);

    /// <summary>Every recorded financial action, newest first, for the audit history screen.</summary>
    Task<IReadOnlyList<AuditRow>> GetAuditTrailAsync(int companyId, DateOnly? from, DateOnly? to,
        int take = 300, CancellationToken ct = default);
}

public sealed record AuditRow(
    long Id, DateTime AtUtc, string Action, string? EntityType, string? EntityId,
    string? Details, string? UserName);

public class FinancialSummaryService : IFinancialSummaryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public FinancialSummaryService(IDbContextFactory<AppDbContext> dbFactory) =>
        _dbFactory = dbFactory;

    public async Task<FinancialSummary> GetAsync(int companyId, DateOnly from, DateOnly to,
        CancellationToken ct = default)
    {
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var bills = db.SalesInvoices.AsNoTracking().Where(i =>
            i.CompanyId == companyId
            && i.Status != InvoiceStatus.Cancelled
            && i.InvoiceDateUtc >= start && i.InvoiceDateUtc < end);

        var sales = await bills.SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0m;
        var billCount = await bills.CountAsync(ct);

        var cancelled = await db.SalesInvoices
            .AsNoTracking()
            .CountAsync(i => i.CompanyId == companyId
                             && i.Status == InvoiceStatus.Cancelled
                             && i.InvoiceDateUtc >= start && i.InvoiceDateUtc < end, ct);

        // Goods brought back over the period, valued at what they were sold for.
        var returns = await db.SalesReturns
            .AsNoTracking()
            .Where(r => r.CompanyId == companyId
                        && r.ReturnedAtUtc >= start && r.ReturnedAtUtc < end)
            .SumAsync(r => (decimal?)r.ReturnAmount, ct) ?? 0m;

        // What was left unpaid at the till is credit, not money in the drawer.
        var soldOnCredit = await bills.SumAsync(i => (decimal?)i.BalanceAmount, ct) ?? 0m;

        var tenders = await db.SalesPayments
            .AsNoTracking()
            .Where(p => db.SalesInvoices.Any(i =>
                i.Id == p.SalesInvoiceId
                && i.CompanyId == companyId
                && i.Status != InvoiceStatus.Cancelled
                && i.InvoiceDateUtc >= start && i.InvoiceDateUtc < end))
            .GroupBy(p => p.Mode)
            .Select(g => new { Mode = g.Key, Total = g.Sum(x => x.Amount) })
            .ToListAsync(ct);

        var soldForCash = tenders.Where(t => t.Mode == PaymentMode.Cash).Sum(t => t.Total);
        var soldForOnline = tenders.Where(t => t.Mode == PaymentMode.Upi).Sum(t => t.Total);

        // Collections against earlier bills. Reversed receipts are money that came back out
        // again, so they stop counting entirely rather than being netted off.
        var receipts = await db.PartyPayments
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && !p.IsReversed
                        && p.PaidAtUtc >= start && p.PaidAtUtc < end)
            .Select(p => new { p.CashAmount, p.OnlineAmount })
            .ToListAsync(ct);

        var vouchers = await db.Vouchers
            .AsNoTracking()
            .Where(v => v.CompanyId == companyId && !v.IsReversed
                        && v.VoucherDateUtc >= start && v.VoucherDateUtc < end)
            .Select(v => new { v.Kind, v.Mode, v.Amount })
            .ToListAsync(ct);

        decimal VoucherTotal(VoucherKind kind, PaymentMode mode) =>
            vouchers.Where(v => v.Kind == kind && v.Mode == mode).Sum(v => v.Amount);

        // The live figure, not a period one: what customers owe right now.
        var outstanding = await db.Parties
            .AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.OutstandingBalance > 0m)
            .SumAsync(p => (decimal?)p.OutstandingBalance, ct) ?? 0m;

        return new FinancialSummary(
            From: from,
            To: to,
            Sales: sales,
            BillCount: billCount,
            CancelledBills: cancelled,
            SoldForCash: soldForCash,
            SoldForOnline: soldForOnline,
            SoldOnCredit: soldOnCredit,
            Returns: returns,
            CustomerOutstanding: outstanding,
            CollectedCash: receipts.Sum(r => r.CashAmount),
            CollectedOnline: receipts.Sum(r => r.OnlineAmount),
            IncomeCash: VoucherTotal(VoucherKind.Income, PaymentMode.Cash),
            IncomeOnline: VoucherTotal(VoucherKind.Income, PaymentMode.Upi),
            ExpenseCash: VoucherTotal(VoucherKind.Expense, PaymentMode.Cash),
            ExpenseOnline: VoucherTotal(VoucherKind.Expense, PaymentMode.Upi));
    }

    public async Task<IReadOnlyList<AuditRow>> GetAuditTrailAsync(
        int companyId, DateOnly? from, DateOnly? to, int take = 300,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.AuditLogs.AsNoTracking().Where(a => a.CompanyId == companyId);

        if (from is DateOnly f)
        {
            var start = f.ToDateTime(TimeOnly.MinValue);
            query = query.Where(a => a.AtUtc >= start);
        }

        if (to is DateOnly t)
        {
            var end = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
            query = query.Where(a => a.AtUtc < end);
        }

        var rows = await query
            .OrderByDescending(a => a.AtUtc)
            .Take(take)
            .Select(a => new
            {
                a.Id, a.AtUtc, a.Action, a.EntityType, a.EntityId, a.Details,
                UserName = db.Users.Where(u => u.Id == a.UserId && u.CompanyId == companyId)
                    .Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new AuditRow(
                r.Id, r.AtUtc, r.Action, r.EntityType, r.EntityId, r.Details, r.UserName))
            .ToList();
    }
}
