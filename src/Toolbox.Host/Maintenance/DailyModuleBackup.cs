using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Maintenance;

/// <summary>
/// Sichert jede Stunde, was an Moduldaten ansteht, möglichst während das Modul schläft. Läuft es eine Stunde später immer noch,
/// hält der Kern es für die Kopie kurz an, sonst bliebe ein viel benutztes Modul ohne Sicherung.
/// </summary>
public sealed class DailyModuleBackup(
    ModuleCatalog catalog, ModuleProcesses processes, ModuleBackups backups, TimeProvider time, ILogger<DailyModuleBackup> logger)
{
    // Etwas unter einer Stunde, sonst rutschte es wegen ein paar Sekunden eine ganze Runde weiter.
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(55);

    // Seit wann die Sicherung eines laufenden Moduls ansteht.
    private readonly Dictionary<string, DateTimeOffset> _waiting = [];

    public async Task RunAsync(CancellationToken ct)
    {
        foreach (var module in catalog.Entries.Select(entry => entry.Installed).OfType<InstalledModule>())
        {
            if (module.Manifest?.DataVersion is null)
                continue;
            // Keine Ausnahme darf hinaus: Die übrigen Module sollen ihre Sicherung bekommen.
            try
            {
                if (!backups.IsDue(module))
                {
                    _waiting.Remove(module.Id);
                    continue;
                }
                if (processes.StateOf(module.Id) is ModuleState.Running or ModuleState.Starting)
                {
                    _waiting.TryAdd(module.Id, time.GetUtcNow());
                    if (time.GetUtcNow() - _waiting[module.Id] < Patience)
                        continue;
                }
                await using var hold = await processes.HoldAsync(module.Id, ct);
                await backups.CreateAsync(module, ModuleBackups.Daily, ct);
                _waiting.Remove(module.Id);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Die Daten von Modul {ModuleId} ließen sich nicht sichern", module.Id);
            }
        }
    }
}
