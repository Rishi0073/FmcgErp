using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FmcgErp.Data;

/// <summary>Used only by `dotnet ef` at design time to build the context for migrations.</summary>
public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DbPaths.BuildConnectionString())
            .Options;

        return new AppDbContext(options);
    }
}
