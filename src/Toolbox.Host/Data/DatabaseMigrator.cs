using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Data;

/// <summary>
/// Bringt die Datenbank beim Start auf den Stand von Kern und Modulen.
/// Ein Fehler im Kern bricht ab, ein Fehler in einem Modul schaltet nur dieses ab.
/// </summary>
public sealed class DatabaseMigrator(
    DataDirectory data,
    ToolboxDatabase database,
    PreMigrationBackup backup,
    ModuleCatalog catalog,
    IEnumerable<ModuleDbRegistration> registrations,
    IServiceScopeFactory scopes,
    ILogger<DatabaseMigrator> logger)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        data.EnsureWritable();
        using var migrationLock = await MigrationLock.AcquireAsync(data, database, ct);
        var existing = new FileInfo(data.DatabaseFile) is { Exists: true, Length: > 0 };

        await using var scope = scopes.CreateAsyncScope();
        var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var pending = await PendingAsync("core", core, ct);

        var modules = new List<(ModuleEntry Entry, Type ContextType)>();
        foreach (var registration in registrations)
        {
            // ModuleCatalog lässt nur Registrierungen unter der ID des eigenen Moduls durch.
            var entry = catalog.Entries.Single(e => e.Id == registration.ModuleId);
            await ForModuleAsync(entry, registration.ContextType, async context =>
            {
                EnsurePrefix(context, entry);
                pending.AddRange(await PendingAsync(entry.Id, context, ct));
                modules.Add((entry, registration.ContextType));
            });
        }

        if (pending.Count == 0)
            backup.Forget();
        else if (existing)
            await backup.CreateOnceAsync(pending, ct);

        await core.Database.MigrateAsync(ct);
        await core.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL", ct);

        foreach (var (entry, contextType) in modules)
            await ForModuleAsync(entry, contextType, context => context.Database.MigrateAsync(ct));

        if (modules.All(m => m.Entry.IsActive))
            backup.Forget();
    }

    // Das Tabellenpräfix kennt erst der erzeugte Kontext, deshalb hier und vor jeder Migration.
    private static void EnsurePrefix(DbContext context, ModuleEntry entry)
    {
        if (context is ModuleDbContext module && module.ModuleId != entry.Id)
            throw new InvalidOperationException(
                $"{context.GetType().Name} nennt im Konstruktor die Modul-ID \"{module.ModuleId}\", "
                + $"das Modul heißt \"{entry.Id}\".");
    }

    /// <returns>Die ausstehenden Migrationen, je Kontext eindeutig benannt.</returns>
    private static async Task<List<string>> PendingAsync(string owner, DbContext context, CancellationToken ct)
        => (await context.Database.GetPendingMigrationsAsync(ct))
            .Select(migration => $"{owner}/{context.GetType().FullName}/{migration}")
            .ToList();

    private async Task ForModuleAsync(ModuleEntry entry, Type contextType, Func<DbContext, Task> action)
    {
        if (!entry.IsActive)
            return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await action((DbContext)scope.ServiceProvider.GetRequiredService(contextType));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Modul {ModuleId} konnte nicht migriert werden", entry.Id);
            entry.Fail($"Migration fehlgeschlagen: {ex.Message}");
        }
    }
}
