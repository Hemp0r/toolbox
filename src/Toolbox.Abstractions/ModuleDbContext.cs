using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Toolbox.Abstractions;

/// <summary>Basis für den DbContext eines Moduls. Alle Tabellen bekommen das Präfix "&lt;id&gt;_".</summary>
public abstract class ModuleDbContext(DbContextOptions options, string moduleId) : DbContext(options)
{
    /// <summary>Bestimmt das Tabellenpräfix und muss die ID des Moduls sein.</summary>
    public string ModuleId => moduleId;

    protected abstract void BuildModel(ModelBuilder model);

    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        BuildModel(modelBuilder);

        // Erst alle Namen lesen: abgeleitete und eingebettete Typen erben den Namen ihres Besitzers.
        var tables = modelBuilder.Model.GetEntityTypes()
            .Select(type => (Type: type, Name: type.GetTableName()))
            .Where(table => table.Name is not null)
            .ToList();
        foreach (var (type, name) in tables)
            type.SetTableName($"{moduleId}_{name}");
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
}

/// <summary>SQLite kennt keine Zeitzone: gespeichert wird UTC, gelesen als UTC.</summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
