using FmcgErp.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Setup;

/// <summary>One backup file on disk, for the Backup &amp; Restore list.</summary>
public sealed record BackupFile(string Path, string FileName, DateTime CreatedAtUtc, long SizeBytes);

public interface IBackupService
{
    /// <summary>
    /// Copies every shop's complete data — there is only ever one database file, shared by all
    /// shops, so backing it up backs up all of them at once. Safe to call while the app is open
    /// and being written to.
    /// </summary>
    Task<string> BackupNowAsync(CancellationToken ct = default);

    /// <summary>Existing backups, newest first.</summary>
    IReadOnlyList<BackupFile> GetBackups();

    /// <summary>
    /// Replaces the live database with a backup. The caller must restart the app afterwards —
    /// every screen already open is reading from connections to the file that just got replaced
    /// out from under it.
    /// </summary>
    Task RestoreAsync(string backupFilePath, CancellationToken ct = default);
}

public class BackupService : IBackupService
{
    /// <summary>
    /// However many times a day someone hits "Backup Now" plus the daily automatic one, keeping
    /// a month of history is enough to recover from almost anything without the folder growing
    /// without bound.
    /// </summary>
    private const int MaxBackupsToKeep = 60;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly string _backupDirectory;
    private readonly string _liveDbFile;

    /// <param name="backupDirectory">
    /// Defaults to the real backup folder; overridable so a test can point it somewhere
    /// disposable instead of the actual user's <c>%LocalAppData%</c>.
    /// </param>
    /// <param name="liveDbFile">Same reasoning as <paramref name="backupDirectory"/>, for restore.</param>
    public BackupService(
        IDbContextFactory<AppDbContext> dbFactory, string? backupDirectory = null, string? liveDbFile = null)
    {
        _dbFactory = dbFactory;
        _backupDirectory = backupDirectory ?? DbPaths.BackupDirectory;
        _liveDbFile = liveDbFile ?? DbPaths.DatabaseFile;
        Directory.CreateDirectory(_backupDirectory);
    }

    public async Task<string> BackupNowAsync(CancellationToken ct = default)
    {
        var fileName = $"fmcgerp-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db";
        var path = System.IO.Path.Combine(_backupDirectory, fileName);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // SQLite's own online-backup mechanism: it produces a complete, consistent copy even
        // while the app holds the live file open and mid-write, unlike a raw file copy — which
        // can capture a database mid-write and produce exactly the corruption this feature
        // exists to protect against.
        var escaped = path.Replace("'", "''");
        await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{escaped}';", ct);

        Prune();
        return path;
    }

    public IReadOnlyList<BackupFile> GetBackups()
    {
        if (!Directory.Exists(_backupDirectory)) return Array.Empty<BackupFile>();

        return Directory.GetFiles(_backupDirectory, "fmcgerp-backup-*.db")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.CreationTimeUtc)
            .Select(f => new BackupFile(f.FullName, f.Name, f.CreationTimeUtc, f.Length))
            .ToList();
    }

    public Task RestoreAsync(string backupFilePath, CancellationToken ct = default)
    {
        if (!File.Exists(backupFilePath))
            throw new InvalidOperationException("That backup file no longer exists.");

        // Every pooled connection has to let go of the live file before it can be replaced, or
        // the copy either fails outright or restores underneath a handle Windows still holds.
        SqliteConnection.ClearAllPools();

        var live = _liveDbFile;
        File.Copy(backupFilePath, live, overwrite: true);

        // A stale WAL/SHM pair from the file being replaced must never linger next to the
        // restored one — they describe writes against a database that no longer exists.
        TryDelete(live + "-wal");
        TryDelete(live + "-shm");

        return Task.CompletedTask;
    }

    private void Prune()
    {
        foreach (var old in GetBackups().Skip(MaxBackupsToKeep))
            TryDelete(old.Path);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }
}
