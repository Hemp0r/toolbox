using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Toolbox.Host.Data;

/// <summary>Nur für "dotnet ef": erzeugt Migrationen, ohne den Kern zu starten.</summary>
internal sealed class CoreDbContextFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>();
        CoreDbContext.Configure(options, "Data Source=design-time.db");
        return new CoreDbContext(options.Options);
    }
}
