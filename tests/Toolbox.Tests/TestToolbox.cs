using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Datenbankteil des Kerns auf einem temporären Datenordner.</summary>
internal sealed class TestToolbox : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly List<ServiceProvider> _providers = [];

    public TestToolbox() => DataDirectory = Path.Combine(_temp, "data");

    public string DataDirectory { get; set; }

    public string DatabaseFile => Path.Combine(DataDirectory, "toolbox.db");

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));

    public ModuleCatalog Catalog { get; private set; } = null!;

    public string[] BackupNames(string pattern = "*")
    {
        var folder = Path.Combine(DataDirectory, "backups");
        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, pattern).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>Entspricht einem Start des Kerns bis vor die Migration.</summary>
    public ServiceProvider Start(string[]? modules = null, Action<IServiceCollection>? configure = null)
    {
        var root = ModuleFolders.CreateRoot(_temp, modules ?? []);
        Catalog = ModuleCatalog.Load([root], [], [], NullLogger.Instance);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Data:Directory"] = DataDirectory })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<Toolbox.Host.Mcp.McpTools>();
        services.AddSingleton(new GroupSettings(false, null));
        services.AddModuleProcesses(ProcessStarter.None);
        services.AddSingleton(Catalog);
        services.AddToolboxDatabase(config);
        configure?.Invoke(services);
        Catalog.ConfigureServices(services, config);

        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    public async Task<ServiceProvider> StartAndMigrate(params string[] modules)
    {
        var provider = Start(modules);
        await Migrate(provider);
        return provider;
    }

    public static Task Migrate(IServiceProvider provider)
        => provider.GetRequiredService<DatabaseMigrator>().MigrateAsync(TestContext.Current.CancellationToken);

    /// <summary>Der DbContext eines Moduls, dessen Typ der Test nicht kennt.</summary>
    public static DbContext ModuleContext(IServiceProvider scoped, string moduleId)
    {
        var registration = scoped.GetServices<ModuleDbRegistration>().Single(r => r.ModuleId == moduleId);
        return (DbContext)scoped.GetRequiredService(registration.ContextType);
    }

    /// <summary>Erste Spalte aller Zeilen, direkt aus der SQLite-Datei.</summary>
    public static async Task<List<string>> Query(string databaseFile, string sql)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection($"Data Source={databaseFile};Pooling=False");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(ct))
            rows.Add(reader.GetValue(0).ToString()!);
        return rows;
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
            provider.Dispose();
        using (var connection = new SqliteConnection($"Data Source={DatabaseFile}"))
            SqliteConnection.ClearPool(connection);
        Directory.Delete(_temp, recursive: true);
    }
}
