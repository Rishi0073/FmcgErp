using FmcgErp.Core.Billing;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Finance;

/// <summary>What the owner types on the Income or Expense voucher form.</summary>
public sealed class VoucherEntry
{
    public VoucherKind Kind { get; set; } = VoucherKind.Expense;
    public string Category { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }

    /// <summary>Cash or Upi only — this system has no card payment.</summary>
    public PaymentMode Mode { get; set; } = PaymentMode.Cash;

    public DateTime? DateUtc { get; set; }
}

public sealed record VoucherRow(
    long Id,
    string VoucherNumber,
    VoucherKind Kind,
    string Category,
    string? Description,
    decimal Amount,
    PaymentMode Mode,
    DateTime VoucherDateUtc,
    bool IsReversed,
    string? ReversalReason,
    string? UserName)
{
    public string ModeLabel => Mode == PaymentMode.Upi ? "Bank / UPI" : "Cash";
    public string KindLabel => Kind == VoucherKind.Income ? "Income" : "Expense";
}

public interface IVoucherService
{
    /// <summary>The categories offered on the form. The owner may type their own.</summary>
    IReadOnlyList<string> SuggestedCategories(VoucherKind kind);

    Task<Voucher> CreateAsync(int companyId, VoucherEntry entry, int? userId,
        CancellationToken ct = default);

    Task<IReadOnlyList<VoucherRow>> GetAsync(int companyId, VoucherKind? kind,
        DateOnly? from, DateOnly? to, int take = 200, CancellationToken ct = default);

    /// <summary>
    /// Reverses a voucher. Nothing is deleted: the original stays and stops counting towards the
    /// totals, so a corrected figure never quietly rewrites yesterday's summary.
    /// </summary>
    Task ReverseAsync(int companyId, long voucherId, string reason, int? userId,
        CancellationToken ct = default);
}

public class VoucherService : IVoucherService
{
    private static readonly string[] ExpenseCategories =
    [
        "Rent", "Petrol", "Electricity", "Transport", "Repairs",
        "Stationery", "Maintenance", "Wages", "Tea & Refreshments", "Miscellaneous",
    ];

    private static readonly string[] IncomeCategories =
    [
        "Scrap Sale", "Commission", "Rent Received", "Other Income", "Miscellaneous",
    ];

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly INumberSeriesService _numbers;

    public VoucherService(IDbContextFactory<AppDbContext> dbFactory, INumberSeriesService numbers)
    {
        _dbFactory = dbFactory;
        _numbers = numbers;
    }

    public IReadOnlyList<string> SuggestedCategories(VoucherKind kind) =>
        kind == VoucherKind.Income ? IncomeCategories : ExpenseCategories;

    public async Task<Voucher> CreateAsync(int companyId, VoucherEntry entry, int? userId,
        CancellationToken ct = default)
    {
        if (entry.Amount <= 0m)
            throw new InvalidOperationException("Enter an amount greater than zero.");

        if (string.IsNullOrWhiteSpace(entry.Category))
            throw new InvalidOperationException("Choose a category.");

        // Cash and bank are the only two ways money moves here; anything else would land in a
        // summary column that does not exist.
        var mode = entry.Mode == PaymentMode.Upi ? PaymentMode.Upi : PaymentMode.Cash;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var date = entry.DateUtc ?? DateTime.UtcNow;
        var series = entry.Kind == VoucherKind.Income ? "IncomeVoucher" : "ExpenseVoucher";

        var voucher = new Voucher
        {
            CompanyId = companyId,
            VoucherNumber = await _numbers.NextAsync(db, companyId, series, date, ct),
            Kind = entry.Kind,
            Category = entry.Category.Trim(),
            Description = entry.Description?.Trim(),
            Amount = entry.Amount,
            Mode = mode,
            VoucherDateUtc = date,
            UserId = userId,
        };

        db.Vouchers.Add(voucher);
        await db.SaveChangesAsync(ct);

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            Action = entry.Kind == VoucherKind.Income ? "IncomeVoucher" : "ExpenseVoucher",
            EntityType = nameof(Voucher),
            EntityId = voucher.Id.ToString(),
            Details = $"{voucher.VoucherNumber} {voucher.Category} {voucher.Amount:N2} " +
                      $"by {(mode == PaymentMode.Upi ? "bank/UPI" : "cash")}",
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return voucher;
    }

    public async Task<IReadOnlyList<VoucherRow>> GetAsync(int companyId, VoucherKind? kind,
        DateOnly? from, DateOnly? to, int take = 200, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.Vouchers.AsNoTracking().Where(v => v.CompanyId == companyId);

        if (kind is VoucherKind k) query = query.Where(v => v.Kind == k);

        if (from is DateOnly f)
        {
            var start = f.ToDateTime(TimeOnly.MinValue);
            query = query.Where(v => v.VoucherDateUtc >= start);
        }

        if (to is DateOnly t)
        {
            var end = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
            query = query.Where(v => v.VoucherDateUtc < end);
        }

        var rows = await query
            .OrderByDescending(v => v.VoucherDateUtc)
            .Take(take)
            .Select(v => new
            {
                v.Id, v.VoucherNumber, v.Kind, v.Category, v.Description,
                v.Amount, v.Mode, v.VoucherDateUtc, v.IsReversed, v.ReversalReason,
                UserName = db.Users.Where(u => u.Id == v.UserId && u.CompanyId == companyId)
                    .Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new VoucherRow(
                r.Id, r.VoucherNumber, r.Kind, r.Category, r.Description, r.Amount,
                r.Mode, r.VoucherDateUtc, r.IsReversed, r.ReversalReason, r.UserName))
            .ToList();
    }

    public async Task ReverseAsync(int companyId, long voucherId, string reason, int? userId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("Give a reason for reversing the voucher.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var voucher = await db.Vouchers
            .FirstOrDefaultAsync(v => v.Id == voucherId && v.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That voucher no longer exists.");

        if (voucher.IsReversed)
            throw new InvalidOperationException("That voucher has already been reversed.");

        voucher.IsReversed = true;
        voucher.ReversedAtUtc = DateTime.UtcNow;
        voucher.ReversalReason = reason.Trim();
        voucher.ReversedByUserId = userId;

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            Action = "VoucherReversed",
            EntityType = nameof(Voucher),
            EntityId = voucher.Id.ToString(),
            Details = $"{voucher.VoucherNumber} for {voucher.Amount:N2} reversed: {reason.Trim()}",
        });

        await db.SaveChangesAsync(ct);
    }
}
