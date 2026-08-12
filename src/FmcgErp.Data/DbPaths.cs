namespace FmcgErp.Data;

/// <summary>
/// Resolves where the SQLite file lives. It deliberately sits under LocalApplicationData rather
/// than beside the executable or in a synced folder — OneDrive/Dropbox lock and re-upload the
/// file mid-write, which corrupts SQLite WAL journals.
/// </summary>
public static class DbPaths
{
    public const string DatabaseFileName = "fmcgerp.db";

    public static string DataDirectory
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FmcgErp");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DatabaseFile => Path.Combine(DataDirectory, DatabaseFileName);

    public static string BackupDirectory
    {
        get
        {
            var dir = Path.Combine(DataDirectory, "Backups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ProductImagesDirectory
    {
        get
        {
            var dir = Path.Combine(DataDirectory, "ProductImages");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string BuildConnectionString(string? databaseFile = null) =>
        $"Data Source={databaseFile ?? DatabaseFile};Cache=Shared;Foreign Keys=True";
}
