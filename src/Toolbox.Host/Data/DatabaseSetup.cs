using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Toolbox.Abstractions;
using Toolbox.Host.Maintenance;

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
        services.AddSingleton<Backups>();
        services.AddSingleton<DatabaseMigrator>();
        services.AddScoped<ICleanupTask, DailyBackupTask>();
        services.AddHostedService<CleanupService>();
        return services;
    }
}
