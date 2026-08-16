using FmcgErp.Core.Security;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Setup;

/// <summary>Everything needed to stand up a brand-new shop: its profile and its first login.</summary>
public sealed record NewCompanyDetails(
    string Name,
    string? City,
    string StateCode,
    string StateName,
    string? Phone,
    string OwnerFullName,
    string OwnerUsername,
    string OwnerPassword);

/// <summary>One row for the Manage Shops list.</summary>
public sealed record CompanyRow(int Id, string Name, string? City, bool IsActive, int UserCount);

public interface ICompanyService
{
    Task<IReadOnlyList<CompanyRow>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Creates a shop that can bill immediately: a default warehouse, an Owner login, and the
    /// same starter category list every shop needs — never demo products or customers, which
    /// belong to one shop's business, not to the software.
    /// </summary>
    Task<Company> CreateAsync(NewCompanyDetails details, CancellationToken ct = default);

    /// <summary>
    /// Hides a shop from the login picker without touching a single row of its data — every
    /// bill, customer and product stays exactly as it was, ready to reappear if reactivated.
    /// </summary>
    Task SetActiveAsync(int companyId, bool isActive, CancellationToken ct = default);

    /// <summary>
    /// True only for a shop that was set up but never actually used — no bills, no products, no
    /// customers. Deleting anything more than that would tear a hole in someone's real records,
    /// which Deactivate exists to avoid; this is only for cleaning up a false start.
    /// </summary>
    Task<bool> CanDeleteAsync(int companyId, CancellationToken ct = default);

    /// <summary>Permanently removes a shop that <see cref="CanDeleteAsync"/> allows — its own
    /// warehouse, categories, brands, settings and owner login included.</summary>
    Task DeleteAsync(int companyId, CancellationToken ct = default);
}

public class CompanyService : ICompanyService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    private static readonly string[] DefaultCategories =
    [
        "Chips", "Biscuits", "Chocolates", "Wafers", "Grocery",
        "Cold Drinks", "Namkeen", "Farsan", "Household", "Others",
    ];

    public CompanyService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task<IReadOnlyList<CompanyRow>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.Companies
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CompanyRow(
                c.Id, c.Name, c.City, c.IsActive,
                db.Users.Count(u => u.CompanyId == c.Id && u.IsActive)))
            .ToListAsync(ct);
    }

    public async Task<Company> CreateAsync(NewCompanyDetails details, CancellationToken ct = default)
    {
        var name = details.Name.Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Give the shop a name.");

        var username = details.OwnerUsername.Trim();
        if (username.Length == 0)
            throw new InvalidOperationException("Choose a username for the owner login.");

        if (string.IsNullOrWhiteSpace(details.OwnerPassword) || details.OwnerPassword.Length < 4)
            throw new InvalidOperationException("The owner password needs to be at least 4 characters.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (await db.Companies.AnyAsync(c => c.Name == name, ct))
            throw new InvalidOperationException($"A shop named '{name}' already exists.");

        var company = new Company
        {
            Name = name,
            LegalName = name,
            City = details.City,
            StateCode = string.IsNullOrWhiteSpace(details.StateCode) ? "27" : details.StateCode,
            StateName = string.IsNullOrWhiteSpace(details.StateName) ? "Maharashtra" : details.StateName,
            Phone = details.Phone,
            // Off by default, same as the very first shop — the owner switches it on once GST
            // registered, from Settings.
            IsGstEnabled = false,
        };
        db.Companies.Add(company);
        await db.SaveChangesAsync(ct);

        db.Warehouses.Add(new Warehouse
        {
            CompanyId = company.Id,
            Name = "Main Store",
            Location = "Shop Floor",
            IsDefault = true,
        });

        // Usernames are unique per shop, not globally — but the owner login for a shop this new
        // cannot collide with anything of its own, so no uniqueness check is needed here beyond
        // what the database index already enforces.
        var (hash, salt) = PasswordHasher.Hash(details.OwnerPassword);
        db.Users.Add(new User
        {
            CompanyId = company.Id,
            Username = username,
            FullName = string.IsNullOrWhiteSpace(details.OwnerFullName)
                ? "Owner" : details.OwnerFullName.Trim(),
            PasswordHash = hash,
            PasswordSalt = salt,
            Role = UserRole.Owner,
        });

        db.Categories.AddRange(
            DefaultCategories.Select(n => new Category { CompanyId = company.Id, Name = n }));

        // A permanent, queryable record that this shop exists and when it was set up — not just
        // a line in a log file that nobody thinks to check until something has already gone
        // wrong. Written inside the same transaction: if the shop fails to commit, there must be
        // no orphaned "created" record claiming otherwise.
        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = company.Id,
            Action = "ShopCreated",
            EntityType = nameof(Company),
            EntityId = company.Id.ToString(),
            Details = $"'{company.Name}' set up with owner login '{username}'.",
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return company;
    }

    public async Task SetActiveAsync(int companyId, bool isActive, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
                      ?? throw new InvalidOperationException("That shop no longer exists.");

        // At least one shop must always be reachable from the login screen, or the app becomes
        // unopenable — there is no other way in.
        if (!isActive && await db.Companies.CountAsync(c => c.IsActive, ct) <= 1)
            throw new InvalidOperationException("At least one shop must stay active.");

        company.IsActive = isActive;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> CanDeleteAsync(int companyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return !await db.SalesInvoices.AnyAsync(i => i.CompanyId == companyId, ct)
               && !await db.Products.AnyAsync(p => p.CompanyId == companyId, ct)
               && !await db.Parties.AnyAsync(p => p.CompanyId == companyId, ct);
    }

    public async Task DeleteAsync(int companyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
                      ?? throw new InvalidOperationException("That shop no longer exists.");

        if (await db.SalesInvoices.AnyAsync(i => i.CompanyId == companyId, ct)
            || await db.Products.AnyAsync(p => p.CompanyId == companyId, ct)
            || await db.Parties.AnyAsync(p => p.CompanyId == companyId, ct))
        {
            throw new InvalidOperationException(
                $"'{company.Name}' has bills, products or customers on it, so deleting it would " +
                "tear a hole in real records. Deactivate it instead.");
        }

        // Everything else a fresh shop could plausibly have picked up before anyone decided to
        // start over — none of it is the kind of history Deactivate exists to protect.
        db.AuditLogs.RemoveRange(db.AuditLogs.Where(a => a.CompanyId == companyId));
        db.NumberSeries.RemoveRange(db.NumberSeries.Where(n => n.CompanyId == companyId));
        db.AppSettings.RemoveRange(db.AppSettings.Where(s => s.CompanyId == companyId));
        db.Vouchers.RemoveRange(db.Vouchers.Where(v => v.CompanyId == companyId));
        db.HeldBills.RemoveRange(db.HeldBills.Where(h => h.CompanyId == companyId));
        db.Categories.RemoveRange(db.Categories.Where(c => c.CompanyId == companyId));
        db.Brands.RemoveRange(db.Brands.Where(b => b.CompanyId == companyId));
        db.Users.RemoveRange(db.Users.Where(u => u.CompanyId == companyId));
        db.Warehouses.RemoveRange(db.Warehouses.Where(w => w.CompanyId == companyId));
        await db.SaveChangesAsync(ct);

        db.Companies.Remove(company);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
