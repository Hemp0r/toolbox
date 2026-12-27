using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

/// <summary>
/// Stellt beim Start den Stand vor einem abgebrochenen Auftrag her und räumt Reste weg. Was in state.json als aktuell steht,
/// gilt. Darf beliebig oft laufen, auch wenn es selbst unterbrochen wurde.
/// </summary>
public static class InstallRecovery
{
    /// <summary>Muss fertig sein, bevor jemand die installierten Module liest. Wirft nie.</summary>
    public static async Task RunAsync(string modulesDirectory, string backupDirectory, ILogger logger)
    {
        var root = Path.GetFullPath(modulesDirectory);
        var backups = new ModuleBackups(backupDirectory, TimeProvider.System);
        try
        {
            if (!Directory.Exists(root))
                return;
            DeleteFolder(ModuleStorage.StagingOf(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Reste in {Directory} ließen sich nicht löschen", root);
        }

        foreach (var folder in FoldersIn(root, logger))
            try
            {
                await RunOnceAsync(folder, backups, logger);
            }
            catch (Exception ex)
            {
                // Es bleibt liegen, wie es ist. Das Modul läuft dann nicht, siehe InstalledModules.
                logger.LogError(ex, "{Folder} ließ sich nach einem Abbruch nicht aufräumen", folder);
            }
    }

    private static string[] FoldersIn(string root, ILogger logger)
    {
        try
        {
            return [.. Directory.GetDirectories(root).Where(folder => ModuleCatalog.IsValidId(Path.GetFileName(folder)))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Der Ordner {Directory} ist nicht lesbar", root);
            return [];
        }
    }

    private static async Task RunOnceAsync(string folder, ModuleBackups backups, ILogger logger)
    {
        var state = PackageState.Read(folder);
        if (state is null)
        {
            // Nur ein Paket und sonst nichts: So weit kam eine neue Installation. Alles andere ist nicht von hier.
            if (IsOnlyPackage(folder))
                DeleteFolder(folder);
            return;
        }
        if (state.Pending is { } pending)
        {
            logger.LogWarning("Der Auftrag für {Folder}, Version {Version}, wurde abgebrochen und wird zurückgenommen",
                folder, pending.To.Version);
            await UndoAsync(folder, state, backups);
            if ((state = PackageState.Read(folder)) is null)
                return;
        }
        Tidy(folder, state);
    }

    internal static bool IsOnlyPackage(string folder)
        => Directory.GetFileSystemEntries(folder).All(entry => Path.GetFileName(entry) is "packages" or PackageState.FileName + ".tmp");

    /// <summary>Nimmt zurück, was in <see cref="PackageState.Pending"/> steht: erst die Daten, dann den Vermerk.</summary>
    /// <exception cref="ModuleStartException">Es ging nicht. Der Vermerk bleibt stehen, damit niemand halbe Daten benutzt.</exception>
    internal static async Task UndoAsync(string folder, PackageState state, ModuleBackups backups)
    {
        var pending = state.Pending!;
        var module = new InstalledModule(Path.GetFileName(folder), folder, "", null, state, null);
        if (pending.Data == DataBefore.None)
            DeleteFolder(module.DataFolder);
        else if (pending.Data == DataBefore.Backup)
            await backups.RestoreAsync(module, pending.Backup!, CancellationToken.None, discardFirst: true);

        if (state is { Current: null, Removed: false })
            DeleteFolder(folder);
        else
            (state with { Pending = null }).Write(folder);
    }

    /// <summary>Löscht alles, worauf state.json nicht zeigt, außer den Daten.</summary>
    internal static void Tidy(string folder, PackageState state)
    {
        foreach (var file in Directory.GetFiles(folder, "*.tmp"))
            File.Delete(file);
        var packages = Path.Combine(folder, "packages");
        if (!Directory.Exists(packages))
            return;
        string[] kept = [.. new[] { state.Current, state.Previous }.OfType<InstalledVersion>().Select(version => version.FolderName)];
        if (kept is [])
        {
            DeleteFolder(packages);
            return;
        }
        foreach (var package in Directory.GetDirectories(packages))
            if (!kept.Contains(Path.GetFileName(package)))
                DeleteFolder(package);
        // Die Beschreibungen neben den Paketen.
        foreach (var file in Directory.GetFiles(packages))
            if (!kept.Any(name => Path.GetFileName(file) is var found && (found == $"{name}.json" || found == name + InstalledModule.ApiEnding)))
                File.Delete(file);
    }

    /// <summary>Folgt keinen Verknüpfungen, sondern entfernt sie nur.</summary>
    internal static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }
}
