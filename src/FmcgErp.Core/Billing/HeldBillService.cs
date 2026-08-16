using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Billing;

/// <summary>A parked bill as it appears in the Held Bills list.</summary>
public sealed record HeldBillSummary(
    long Id,
    Guid SessionId,
    int? CustomerId,
    string CustomerName,
    PriceTier PriceTier,
    int ItemCount,
    decimal Total,
    DateTime HeldAtUtc)
{
    /// <summary>"2 min", "1 hr 10 min" — how long this customer has been kept waiting.</summary>
    public string WaitingFor
    {
        get
        {
            var span = DateTime.UtcNow - HeldAtUtc;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min";

            var hours = (int)span.TotalHours;
            var minutes = span.Minutes;
            return minutes == 0 ? $"{hours} hr" : $"{hours} hr {minutes} min";
        }
    }
}

public interface IHeldBillService
{
    /// <summary>
    /// Parks a bill. Returns the session id, which is what identifies this cart from now on —
    /// two held bills must never be able to merge into one another.
    /// </summary>
    Task<Guid> HoldAsync(int companyId, BillDraft draft, Guid? existingSession, int? userId,
        CancellationToken ct = default);

    Task<IReadOnlyList<HeldBillSummary>> GetHeldAsync(int companyId, CancellationToken ct = default);

    /// <summary>Reads a parked bill back in full, exactly as it was left.</summary>
    Task<HeldBill?> GetAsync(int companyId, Guid sessionId, CancellationToken ct = default);

    /// <summary>Removes a parked bill — after it is resumed, or when the cashier discards it.</summary>
    Task DeleteAsync(int companyId, Guid sessionId, CancellationToken ct = default);
}

/// <summary>
/// Keeps parked bills in the database rather than in memory, so closing the application — or
/// losing power at the counter — does not throw away an order a customer is waiting on.
/// </summary>
public class HeldBillService : IHeldBillService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public HeldBillService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task<Guid> HoldAsync(int companyId, BillDraft draft, Guid? existingSession,
        int? userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // Re-holding a bill that was already parked replaces it rather than leaving a stale copy
        // behind, which is how two carts would otherwise start drifting apart.
        var session = existingSession ?? Guid.NewGuid();

        var existing = await db.HeldBills
            .Include(h => h.Lines)
            .FirstOrDefaultAsync(h => h.CompanyId == companyId && h.SessionId == session, ct);

        if (existing is not null) db.HeldBills.Remove(existing);

        var held = new HeldBill
        {
            CompanyId = companyId,
            SessionId = session,
            CustomerId = draft.CustomerId,
            CustomerName = draft.CustomerName,
            PriceTier = draft.PriceTier,
            HeldAtUtc = DateTime.UtcNow,
            UserId = userId,
        };

        foreach (var line in draft.Lines)
        {
            held.Lines.Add(new HeldBillLine
            {
                ProductId = line.ProductId,
                IsQuickSale = line.IsQuickSale,
                Origin = line.Origin,
                ProductName = line.ProductName,
                ProductNameHindi = line.ProductNameHindi,
                ProductNameTamil = line.ProductNameTamil,
                UomCode = line.UomCode,
                HsnCode = line.HsnCode,
                GstRate = line.GstRate,
                CessRate = line.CessRate,
                IsPriceInclusiveOfTax = line.IsPriceInclusiveOfTax,
                CostPrice = line.CostPrice,
                Mrp = line.Mrp,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
            });
        }

        db.HeldBills.Add(held);
        await db.SaveChangesAsync(ct);

        return session;
    }

    public async Task<IReadOnlyList<HeldBillSummary>> GetHeldAsync(
        int companyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.HeldBills
            .AsNoTracking()
            .Where(h => h.CompanyId == companyId)
            .OrderBy(h => h.HeldAtUtc)
            .Select(h => new HeldBillSummary(
                h.Id,
                h.SessionId,
                h.CustomerId,
                h.CustomerName ?? "Cash Customer",
                h.PriceTier,
                h.Lines.Count,
                h.Lines.Sum(l => (decimal?)(l.Quantity * l.UnitPrice)) ?? 0m,
                h.HeldAtUtc))
            .ToListAsync(ct);
    }

    public async Task<HeldBill?> GetAsync(int companyId, Guid sessionId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.HeldBills
            .AsNoTracking()
            .Include(h => h.Lines)
            .FirstOrDefaultAsync(h => h.CompanyId == companyId && h.SessionId == sessionId, ct);
    }

    public async Task DeleteAsync(int companyId, Guid sessionId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var held = await db.HeldBills
            .Include(h => h.Lines)
            .FirstOrDefaultAsync(h => h.CompanyId == companyId && h.SessionId == sessionId, ct);

        if (held is null) return;

        db.HeldBills.Remove(held);
        await db.SaveChangesAsync(ct);
    }
}
