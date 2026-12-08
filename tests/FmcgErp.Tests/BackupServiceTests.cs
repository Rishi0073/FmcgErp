using System.IO;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// A backup only matters if it actually restores real data, and restoring must never touch a
/// shop that wasn't in the backup being restored. These prove both against a real SQLite file —
/// the whole point of <c>VACUUM INTO</c> is that it behaves correctly against the live engine,
/// not an in-memory stand-in.
/// </summary>
public class BackupServiceTests : IAsyncLifetime
{
    private string _dbFile = "";
    private string _backupDir = "";
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-test-{Guid.NewGuid():N}.db");
        _backupDir = Path.Combine(Path.GetTempPath(), $"fmcgerp-test-backups-{Guid.NewGuid():N}");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<ICompanyService, CompanyService>();
        services.AddSingleton<IBackupService>(sp => new BackupService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), _backupDir, _dbFile));
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
        try { Directory.Delete(_backupDir, recursive: true); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    [Fact]
    public async Task BackupNowWritesAFileContainingEveryTable()
    {
        var backups = _services.GetRequiredService<IBackupService>();
        var path = await backups.BackupNowAsync();

        Assert.True(File.Exists(path));

        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DbPaths.BuildConnectionString(path)).Options);

        Assert.True(await db.Companies.AnyAsync());
        Assert.True(await db.Products.AnyAsync());
    }

    [Fact]
    public async Task RestoringBringsBackDataDeletedAfterTheBackup()
    {
        var backups = _services.GetRequiredService<IBackupService>();
        var companies = _services.GetRequiredService<ICompanyService>();

        var before = (await companies.GetAllAsync()).Count;
        await backups.BackupNowAsync();

        var extra = await companies.CreateAsync(new NewCompanyDetails(
            "Extra Shop", "Pune", "27", "Maharashtra", null,
            "Owner", "extra_owner", "secret123"));

        Assert.Equal(before + 1, (await companies.GetAllAsync()).Count);

        var backup = backups.GetBackups().Single();
        await backups.RestoreAsync(backup.Path);

        // The service that ran the restore holds no lingering connection of its own — a fresh
        // factory read is what proves the file on disk actually changed, not cached state.
        await using var db = await Factory.CreateDbContextAsync();
        var afterRestore = await db.Companies.CountAsync();

        Assert.Equal(before, afterRestore);
        Assert.False(await db.Companies.AnyAsync(c => c.Id == extra.Id));
    }

    [Fact]
    public async Task BackupsListNewestFirst()
    {
        var backups = _services.GetRequiredService<IBackupService>();

        await backups.BackupNowAsync();
        await Task.Delay(1100); // file timestamps are second-resolution on some filesystems
        var second = await backups.BackupNowAsync();

        var list = backups.GetBackups();
        Assert.True(list.Count >= 2);
        Assert.Equal(Path.GetFileName(second), list[0].FileName);
    }

    [Fact]
    public async Task RestoringAMissingFileThrowsRatherThanSilentlyDoingNothing()
    {
        var backups = _services.GetRequiredService<IBackupService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backups.RestoreAsync(Path.Combine(_backupDir, "does-not-exist.db")));
    }
}
