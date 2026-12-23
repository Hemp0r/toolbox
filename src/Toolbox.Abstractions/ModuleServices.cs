using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Toolbox.Abstractions;

/// <summary>Verbindung zur zentralen Datenbank, vom Kern bereitgestellt.</summary>
public sealed record ToolboxDatabase(string ConnectionString);

/// <summary>Sagt dem Kern, welche DbContexte er migrieren muss.</summary>
public sealed record ModuleDbRegistration(string ModuleId, Type ContextType);

public static class ModuleServices
{
    /// <summary>Bindet den DbContext eines Moduls an die zentrale Datenbank.</summary>
    /// <param name="moduleId">Die ID des Moduls, dieselbe wie im Konstruktor des Kontexts.</param>
    public static IServiceCollection AddModuleDbContext<T>(this IServiceCollection services, string moduleId)
        where T : ModuleDbContext
    {
        services.AddDbContext<T>((provider, options) => options.UseSqlite(
            provider.GetRequiredService<ToolboxDatabase>().ConnectionString,
            sqlite => sqlite.MigrationsHistoryTable($"{moduleId}___EFMigrationsHistory")));
        services.AddSingleton(new ModuleDbRegistration(moduleId, typeof(T)));
        return services;
    }
}
