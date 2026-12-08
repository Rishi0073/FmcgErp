using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Catalog;

/// <summary>A category as it appears on the counter's category strip.</summary>
public sealed record CategoryRow(int Id, string Name, int SortOrder, bool IsActive, int ProductCount);

public interface ICategoryService
{
    Task<IReadOnlyList<CategoryRow>> GetAsync(int companyId, bool includeDisabled = false,
        CancellationToken ct = default);

    Task<Category> CreateAsync(int companyId, string name, CancellationToken ct = default);

    Task RenameAsync(int companyId, int categoryId, string name, CancellationToken ct = default);

    /// <summary>Moves a category up or down the strip. Delta is -1 or +1.</summary>
    Task ReorderAsync(int companyId, int categoryId, int delta, CancellationToken ct = default);

    /// <summary>
    /// Hides a category from the counter without touching the products in it. There is no
    /// delete: removing a category that still has goods in it would orphan them silently.
    /// </summary>
    Task SetActiveAsync(int companyId, int categoryId, bool isActive, CancellationToken ct = default);
}

public class CategoryService : ICategoryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public CategoryService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    public async Task<IReadOnlyList<CategoryRow>> GetAsync(int companyId,
        bool includeDisabled = false, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.Categories.AsNoTracking().Where(c => c.CompanyId == companyId);
        if (!includeDisabled) query = query.Where(c => c.IsActive);

        return await query
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .Select(c => new CategoryRow(
                c.Id, c.Name, c.SortOrder, c.IsActive,
                db.Products.Count(p => p.CategoryId == c.Id && p.CompanyId == companyId)))
            .ToListAsync(ct);
    }

    public async Task<Category> CreateAsync(int companyId, string name,
        CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Give the category a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var clash = await db.Categories.AnyAsync(
            c => c.CompanyId == companyId && c.Name.ToUpper() == name.ToUpper(), ct);

        if (clash) throw new InvalidOperationException($"'{name}' already exists.");

        // Lands at the end of the strip, where the owner expects a new one to appear.
        var last = await db.Categories
            .Where(c => c.CompanyId == companyId)
            .MaxAsync(c => (int?)c.SortOrder, ct) ?? 0;

        var category = new Category
        {
            CompanyId = companyId,
            Name = name,
            SortOrder = last + 1,
            IsActive = true,
        };

        db.Categories.Add(category);
        await db.SaveChangesAsync(ct);

        return category;
    }

    public async Task RenameAsync(int companyId, int categoryId, string name,
        CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Give the category a name.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var category = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == categoryId && c.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That category no longer exists.");

        var clash = await db.Categories.AnyAsync(
            c => c.CompanyId == companyId && c.Id != categoryId
                 && c.Name.ToUpper() == name.ToUpper(), ct);

        if (clash) throw new InvalidOperationException($"'{name}' already exists.");

        category.Name = name;
        await db.SaveChangesAsync(ct);
    }

    public async Task ReorderAsync(int companyId, int categoryId, int delta,
        CancellationToken ct = default)
    {
        if (delta == 0) return;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var all = await db.Categories
            .Where(c => c.CompanyId == companyId)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .ToListAsync(ct);

        var index = all.FindIndex(c => c.Id == categoryId);
        if (index < 0) return;

        var target = index + Math.Sign(delta);
        if (target < 0 || target >= all.Count) return;

        (all[index], all[target]) = (all[target], all[index]);

        // Renumbered from scratch: the stored orders may have gaps or duplicates from earlier
        // edits, and swapping two numbers would not reliably move anything.
        for (var i = 0; i < all.Count; i++) all[i].SortOrder = i + 1;

        await db.SaveChangesAsync(ct);
    }

    public async Task SetActiveAsync(int companyId, int categoryId, bool isActive,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var category = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == categoryId && c.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("That category no longer exists.");

        category.IsActive = isActive;
        await db.SaveChangesAsync(ct);
    }
}
