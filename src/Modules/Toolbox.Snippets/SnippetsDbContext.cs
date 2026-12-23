using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

public sealed class SnippetsDbContext(DbContextOptions<SnippetsDbContext> options)
    : ModuleDbContext(options, "snippets")
{
    public DbSet<Snippet> Snippets => Set<Snippet>();

    /// <summary>Die Snippets eines Nutzers, ohne die abgelaufenen: die gelten als nicht vorhanden.</summary>
    public IQueryable<Snippet> VisibleTo(Guid userId, DateTime now)
        => Snippets.Where(s => s.UserId == userId && (s.ExpiresAt == null || s.ExpiresAt > now));

    /// <summary>Alles, was von diesem Nutzer gespeichert ist, auch schon Abgelaufenes.</summary>
    public async Task<(int Count, long Bytes)> UsageAsync(Guid userId, CancellationToken ct)
    {
        var stored = Snippets.Where(s => s.UserId == userId);
        return (await stored.CountAsync(ct), await stored.SumAsync(s => s.Size, ct));
    }

    protected override void BuildModel(ModelBuilder model)
        => model.Entity<Snippet>(snippet =>
        {
            snippet.ToTable("snippets");
            snippet.HasIndex(s => new { s.UserId, s.CreatedAt });
            // Für die Obergrenzen: Verbrauch und Abgelaufenes stehen im Index. In der Zeile liegen die
            // Spalten hinter dem Inhalt, den SQLite sonst mitlesen müsste.
            snippet.HasIndex(s => new { s.UserId, s.ExpiresAt, s.Size });
        });
}

/// <summary>Nur für "dotnet ef": erzeugt Migrationen, ohne den Kern zu starten.</summary>
internal sealed class SnippetsDbContextFactory : IDesignTimeDbContextFactory<SnippetsDbContext>
{
    public SnippetsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SnippetsDbContext>()
            .UseSqlite(
                "Data Source=design-time.db",
                sqlite => sqlite.MigrationsHistoryTable("snippets___EFMigrationsHistory"));
        return new SnippetsDbContext(options.Options);
    }
}
