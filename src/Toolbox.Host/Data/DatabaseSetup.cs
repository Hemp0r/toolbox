using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Toolbox.Abstractions;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Data;

public static class DatabaseSetup
{
    /// <summary>Datenbank, Sicherung und Aufräumen. Erwartet den <c>ModuleCatalog</c> im Container.</summary>
    public static IServiceCollection AddToolboxDatabase(this IServiceCollection services, IConfiguration config)
    {
        var data = new DataDirectory(config["Data:Directory"] ?? "/data");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = data.DatabaseFile }.ToString();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(data);
        services.AddSingleton(new ToolboxDatabase(connectionString));
        services.AddDbContext<CoreDbContext>(options => CoreDbContext.Configure(options, connectionString));
        services.AddScoped<ModuleStates>();
        services.AddSingleton<Backups>();
        services.AddSingleton<PreMigrationBackup>();
        services.AddSingleton<DatabaseMigrator>();
        services.AddScoped<ICleanupTask, DailyBackupTask>();
        // Liest die Registrierungen erst später, wenn auch die Module ihre eingetragen haben.
        services.AddSingleton(_ => new CleanupTasks(services));
        services.AddHostedService<CleanupService>();
        return services;
    }
}
