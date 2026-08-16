using System.IO;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Security;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// A new shop has to be immediately usable — a default warehouse and a working Owner login —
/// and two shops must never see each other's data. These drive the real service against a real
/// SQLite file to prove both.
/// </summary>
public class CompanyServiceTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-test-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<ICompanyService, CompanyService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private static NewCompanyDetails SampleDetails(string name) => new(
        name, "Pune", "27", "Maharashtra", "9876500000",
        "New Owner", "owner_" + name.ToLowerInvariant().Replace(" ", ""), "secret123");

    [Fact]
    public async Task CreatingAShopGivesItAWarehouseAndAWorkingOwnerLogin()
    {
        var companies = _services.GetRequiredService<ICompanyService>();

        var created = await companies.CreateAsync(SampleDetails("ABC Wholesale Store"));

        await using var db = await Factory.CreateDbContextAsync();

        var warehouse = await db.Warehouses.FirstOrDefaultAsync(w => w.CompanyId == created.Id);
        Assert.NotNull(warehouse);
        Assert.True(warehouse!.IsDefault);

        var owner = await db.Users.FirstOrDefaultAsync(u => u.CompanyId == created.Id);
        Assert.NotNull(owner);
        Assert.Equal(UserRole.Owner, owner!.Role);
        Assert.True(PasswordHasher.Verify("secret123", owner.PasswordHash, owner.PasswordSalt));

        var categories = await db.Categories.CountAsync(c => c.CompanyId == created.Id);
        Assert.True(categories > 0);
    }

    [Fact]
    public async Task TwoShopsNeverShareACategoryOrAUser()
    {
        var companies = _services.GetRequiredService<ICompanyService>();

        var shopA = await companies.CreateAsync(SampleDetails("Shop A"));
        var shopB = await companies.CreateAsync(SampleDetails("Shop B"));

        await using var db = await Factory.CreateDbContextAsync();

        var shopACategoryIds = await db.Categories
            .Where(c => c.CompanyId == shopA.Id).Select(c => c.Id).ToListAsync();
        var shopBCategoryIds = await db.Categories
            .Where(c => c.CompanyId == shopB.Id).Select(c => c.Id).ToListAsync();

        Assert.Empty(shopACategoryIds.Intersect(shopBCategoryIds));

        var shopAUser = await db.Users.SingleAsync(u => u.CompanyId == shopA.Id);
        var shopBUser = await db.Users.SingleAsync(u => u.CompanyId == shopB.Id);
        Assert.NotEqual(shopAUser.Id, shopBUser.Id);
    }

    [Fact]
    public async Task CannotCreateTwoShopsWithTheSameName()
    {
        var companies = _services.GetRequiredService<ICompanyService>();
        await companies.CreateAsync(SampleDetails("Duplicate Shop"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            companies.CreateAsync(SampleDetails("Duplicate Shop")));
    }

    [Fact]
    public async Task DeactivatingAShopHidesItWithoutTouchingItsData()
    {
        var companies = _services.GetRequiredService<ICompanyService>();
        var created = await companies.CreateAsync(SampleDetails("Deactivate Me"));

        await companies.SetActiveAsync(created.Id, isActive: false);

        var rows = await companies.GetAllAsync();
        var row = rows.Single(r => r.Id == created.Id);
        Assert.False(row.IsActive);

        // The shop's own rows must still be there, untouched.
        await using var db = await Factory.CreateDbContextAsync();
        Assert.True(await db.Warehouses.AnyAsync(w => w.CompanyId == created.Id));
        Assert.True(await db.Users.AnyAsync(u => u.CompanyId == created.Id));
    }

    [Fact]
    public async Task CannotDeactivateTheLastActiveShop()
    {
        var companies = _services.GetRequiredService<ICompanyService>();

        // The seeded database already has one active company; deactivating it would leave
        // nothing reachable from the login screen.
        var seeded = (await companies.GetAllAsync()).Single();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            companies.SetActiveAsync(seeded.Id, isActive: false));
    }

    [Fact]
    public async Task AnUnusedShopCanBeDeletedPermanently()
    {
        var companies = _services.GetRequiredService<ICompanyService>();
        var created = await companies.CreateAsync(SampleDetails("Never Used"));

        Assert.True(await companies.CanDeleteAsync(created.Id));

        await companies.DeleteAsync(created.Id);

        await using var db = await Factory.CreateDbContextAsync();
        Assert.False(await db.Companies.AnyAsync(c => c.Id == created.Id));
        Assert.False(await db.Warehouses.AnyAsync(w => w.CompanyId == created.Id));
        Assert.False(await db.Users.AnyAsync(u => u.CompanyId == created.Id));
        Assert.False(await db.Categories.AnyAsync(c => c.CompanyId == created.Id));
    }

    [Fact]
    public async Task DeletingAnUnusedShopFreesItsNameForReuse()
    {
        // This is the exact scenario that motivated the feature: a shop that failed to be useful
        // blocking its own name from ever being tried again.
        var companies = _services.GetRequiredService<ICompanyService>();
        var first = await companies.CreateAsync(SampleDetails("Retry Me"));
        await companies.DeleteAsync(first.Id);

        var second = await companies.CreateAsync(SampleDetails("Retry Me"));
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task AShopWithAnyRealDataCannotBeDeleted()
    {
        var companies = _services.GetRequiredService<ICompanyService>();
        var created = await companies.CreateAsync(SampleDetails("Has A Customer"));

        await using (var db = await Factory.CreateDbContextAsync())
        {
            db.Parties.Add(new Party
            {
                CompanyId = created.Id, Type = PartyType.Customer, Name = "Someone",
            });
            await db.SaveChangesAsync();
        }

        Assert.False(await companies.CanDeleteAsync(created.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => companies.DeleteAsync(created.Id));

        // Refused, not partially applied — the shop must still be exactly as it was.
        var rows = await companies.GetAllAsync();
        Assert.Contains(rows, r => r.Id == created.Id);
    }
}
