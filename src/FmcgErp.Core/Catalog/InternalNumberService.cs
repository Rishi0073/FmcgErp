using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

/// <summary>Raised when a number is already taken, naming the product holding it.</summary>
public sealed class InternalNumberInUseException : Exception
{
    public InternalNumberInUseException(int number, string productName)
        : base($"This Internal Search Number is already assigned to {productName}.")
    {
        Number = number;
        ProductName = productName;
    }

    public int Number { get; }
    public string ProductName { get; }
}

public interface IInternalNumberService
{
    /// <summary>The lowest number not currently in use, starting at 1.</summary>
    Task<int> NextAvailableAsync(AppDbContext db, int companyId, CancellationToken ct = default);

    /// <summary>Throws if the number belongs to a different product.</summary>
    Task GuardIsFreeAsync(AppDbContext db, int companyId, int number, int? exceptProductId,
        CancellationToken ct = default);
}

public class InternalNumberService : IInternalNumberService
{
    /// <summary>
    /// Fills the first gap rather than continuing past the highest number.
    ///
    /// Numbers get freed as products are deleted or renumbered, and a counter that only ever
    /// climbed would soon have the shop typing four digits for a handful of loose items. Gaps
    /// are exactly the short numbers worth reusing.
    /// </summary>
    public async Task<int> NextAvailableAsync(
        AppDbContext db, int companyId, CancellationToken ct = default)
    {
        var used = await db.Products
            .Where(p => p.CompanyId == companyId && p.InternalNumber != null)
            .Select(p => p.InternalNumber!.Value)
            .OrderBy(n => n)
            .ToListAsync(ct);

        var expected = 1;
        foreach (var number in used)
        {
            if (number > expected) break;   // found the gap
            if (number == expected) expected++;
        }

        return expected;
    }

    public async Task GuardIsFreeAsync(
        AppDbContext db, int companyId, int number, int? exceptProductId,
        CancellationToken ct = default)
    {
        if (number <= 0)
            throw new InvalidOperationException("An Internal Search Number must be 1 or more.");

        var holder = await db.Products
            .Where(p => p.CompanyId == companyId
                        && p.InternalNumber == number
                        && p.Id != (exceptProductId ?? 0))
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct);

        if (holder is not null) throw new InternalNumberInUseException(number, holder);
    }
}
