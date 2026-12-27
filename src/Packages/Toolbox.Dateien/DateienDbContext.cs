using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

public sealed class DateienDbContext(DbContextOptions<DateienDbContext> options)
    : ModuleDbContext(options, "dateien")
{
    public DbSet<StoredFile> Files => Set<StoredFile>();

    protected override void BuildModel(ModelBuilder model)
        => model.Entity<StoredFile>(entity =>
        {
            // Das Präfix "dateien_" setzt ModuleDbContext davor.
            entity.ToTable("files");
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
        });
}

/// <summary>Nur für "dotnet ef": erzeugt Migrationen, ohne den Kern zu starten.</summary>
internal sealed class DateienDbContextFactory : IDesignTimeDbContextFactory<DateienDbContext>
{
    public DateienDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DateienDbContext>()
            .UseSqlite(
                "Data Source=design-time.db",
                sqlite => sqlite.MigrationsHistoryTable("dateien___EFMigrationsHistory"));
        return new DateienDbContext(options.Options);
    }
}
