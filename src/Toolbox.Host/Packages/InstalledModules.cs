using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

[JsonConverter(typeof(CamelCaseEnum<PackageSource>))]
public enum PackageSource
{
    /// <summary>Kam mit dem Image und ist so vertrauenswürdig wie der Kern.</summary>
    Image,
    Upload,

    /// <summary>Aus dem Katalog der Toolbox, gebaut aus demselben Quellcode wie das Image. Der Kern vertraut ihm genauso.</summary>
    Catalog,
}

/// <summary>Ein Modul, das als Paket installiert ist und im eigenen Prozess läuft.</summary>
/// <param name="Folder">Enthält state.json, packages und data.</param>
/// <param name="TempFolder">Für Socket und Zwischendateien, bei jedem Start leer.</param>
/// <param name="State">null, wenn state.json nicht lesbar ist.</param>
/// <param name="Manifest">null, wenn es sich nicht lesen ließ; dann steht der Grund in <paramref name="Error"/>.</param>
public sealed record InstalledModule(
    string Id, string Folder, string TempFolder, ModuleManifest? Manifest, PackageState? State, Text? Error)
{
    /// <summary>Für das Modul nur lesbar.</summary>
    public string PackageFolder => Path.Combine(Folder, "packages", Current.FolderName);

    /// <summary>Was das Modul über sich sagt, vom Kern aufgehoben, damit er es dafür nicht wecken muss.</summary>
    public string DescriptionFile => Path.Combine(Folder, "packages", $"{Current.FolderName}.json");

    /// <summary>Was es über seine API sagt, schon geprüft. Fehlt, wenn es nichts Brauchbares sagt.</summary>
    public string ApiFile => Path.Combine(Folder, "packages", $"{Current.FolderName}{ApiEnding}");

    internal const string ApiEnding = ".api.json";

    public string DataFolder => Path.Combine(Folder, "data");

    public string Socket => Path.Combine(TempFolder, "module.sock");

    /// <summary>Wie das Modul für Nutzer heißt.</summary>
    public Text Name => Manifest?.Name ?? Text.Verbatim(Id);

    /// <summary>Im Zweifel fremd.</summary>
    public PackageSource Source => State?.Current?.Source ?? PackageSource.Upload;

    private InstalledVersion Current => State?.Current ?? throw new InvalidOperationException($"The module \"{Id}\" cannot run.");
}

/// <summary>Findet beim Start, was unter Modules:Directory installiert ist.</summary>
public static class InstalledModules
{
    /// <summary>Die Architektur dieses Servers, wie sie in module.json steht.</summary>
    internal static string Arch { get; } = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "amd64" : "arm64";

    /// <summary>Was nicht laufen kann, kommt mit Grund zurück und bleibt unverändert liegen.</summary>
    public static IReadOnlyList<InstalledModule> Load(ModuleStorage storage, ILogger logger)
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(storage.Root);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The folder {Directory} is not readable, installed modules are missing", storage.Root);
            return [];
        }

        var modules = new List<InstalledModule>();
        foreach (var folder in folders.Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileName(folder);
            // Hier bereitet der Kern Pakete vor.
            if (id.StartsWith('.'))
                continue;
            if (!ModuleCatalog.IsValidId(id) || !File.Exists(Path.Combine(folder, PackageState.FileName)))
            {
                logger.LogWarning("{Folder} is not an installed module and is skipped", folder);
                continue;
            }

            var module = Read(storage, id);
            // Entfernt, nur die Daten sind noch da.
            if (module is { Error: null, State.Removed: true })
                continue;
            if (module.Error is not null)
                logger.LogError("Module {ModuleId} cannot run: {Error}", id, module.Error);
            else
                logger.LogInformation("Module {ModuleId} {Version} is installed", id, module.Manifest!.Version);
            modules.Add(module);
        }

        var running = modules.Where(module => module is { Error: null, Manifest.Run: not null }).Select(module => module.Id).ToList();
        WarnIfOpen(storage.Protection, running, logger);
        return modules;
    }

    /// <summary>Schreibt ins Log, wenn der Server diese Module nicht ganz abschotten kann.</summary>
    internal static void WarnIfOpen(Protection protection, IReadOnlyCollection<string> ids, ILogger logger)
    {
        if (ids.Count > 0 && protection is not { Files: true, Network: true, Signals: true })
            logger.LogWarning(
                "This server only isolates modules in part. Files: {Files}, network: {Network}, signals: {Signals}. Affected: {Modules}",
                protection.Files, protection.Network, protection.Signals, string.Join(", ", ids));
    }

    /// <summary>Was unter dieser ID installiert ist. Kann es nicht laufen, steht der Grund dabei.</summary>
    public static InstalledModule Read(ModuleStorage storage, string id)
    {
        var module = Describe(storage, id, null);
        PackageState? state;
        try
        {
            state = PackageState.Read(module.Folder);
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            return module with { Error = Text.From(ex) };
        }
        module = module with { State = state };
        // Beim Start schon einmal versucht, siehe InstallRecovery.
        if (state?.Pending is { } pending)
            return module with
            {
                Error = pending.Backup is { } backup
                    ? T($"The change to {pending.To.Version} was interrupted, and the previous state could not be restored (backup {backup}). Free up space if the disk is full, and restart Toolbox.")
                    : T($"The change to {pending.To.Version} was interrupted, and the previous state could not be restored. Free up space if the disk is full, and restart Toolbox."),
            };
        return state?.Current is not null ? Read(storage, id, state)
            : state is { Removed: true } ? module : module with { Error = T($"The installation was not completed.") };
    }

    /// <summary>Dasselbe für einen Zustand, der noch nicht gilt.</summary>
    /// <param name="state">Mit einer aktuellen Version.</param>
    internal static InstalledModule Read(ModuleStorage storage, string id, PackageState state)
    {
        var module = Describe(storage, id, state);
        var version = state.Current!.Version;
        try
        {
            var file = Path.Combine(module.PackageFolder, ModuleManifest.FileName);
            if (!File.Exists(file))
                return module with { Error = T($"The package of version {version} is missing.") };

            var manifest = ModuleManifest.Parse(File.ReadAllBytes(file));
            if (manifest.Id != id || manifest.Version.ToString() != version)
                return module with
                {
                    Error = T($"The package says \"{manifest.Id}\" {manifest.Version}, but \"{id}\" {version} is installed."),
                };
            return module with { Manifest = manifest, Error = FindError(storage, manifest, module.Source) };
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            return module with { Error = Text.From(ex) };
        }
    }

    internal static InstalledModule Describe(ModuleStorage storage, string id, PackageState? state)
        => new(id, storage.FolderOf(id), Path.Combine(storage.TempRoot, id), null, state, null);

    /// <returns>Warum dieses Paket auf diesem Server nicht laufen darf; null, wenn nichts dagegen spricht.</returns>
    internal static Text? FindError(ModuleStorage storage, ModuleManifest manifest, PackageSource source)
    {
        if (manifest.Arch is { } needed && needed != Arch)
            return T($"The package only runs on {needed}, this server is {Arch}.");
        if (PackageDownloads.FindMissing(manifest.Downloads, Arch) is { } missing)
            return PackageDownloads.Missing(missing, Arch).Explanation;
        // Was mit dem Image kam, ist so vertrauenswürdig wie der Kern selbst.
        return source == PackageSource.Upload && manifest.Run is not null
            && !storage.Protection.Files && !storage.AllowUnprotected
                ? T($"This server cannot isolate modules. Modules from other sources only run with Modules__AllowUnprotected=true.")
                : null;
    }
}
