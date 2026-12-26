using System.Runtime.InteropServices;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

public enum PackageSource
{
    /// <summary>Kam mit dem Image und ist so vertrauenswürdig wie der Kern.</summary>
    Image,
    Upload,
}

/// <summary>Ein Modul, das als Paket installiert ist und im eigenen Prozess läuft.</summary>
/// <param name="Folder">Enthält state.json, packages und data.</param>
/// <param name="TempFolder">Für Socket und Zwischendateien, bei jedem Start leer.</param>
/// <param name="State">null, wenn state.json nicht lesbar ist.</param>
/// <param name="Manifest">null, wenn es sich nicht lesen ließ; dann steht der Grund in <paramref name="Error"/>.</param>
public sealed record InstalledModule(
    string Id, string Folder, string TempFolder, ModuleManifest? Manifest, PackageState? State, string? Error)
{
    /// <summary>Für das Modul nur lesbar.</summary>
    public string PackageFolder => Path.Combine(Folder, "packages", Current.FolderName);

    /// <summary>Was das Modul über sich sagt, vom Kern aufgehoben, damit er es dafür nicht wecken muss.</summary>
    public string DescriptionFile => Path.Combine(Folder, "packages", $"{Current.FolderName}.json");

    public string DataFolder => Path.Combine(Folder, "data");

    public string Socket => Path.Combine(TempFolder, "module.sock");

    /// <summary>Wie das Modul für Nutzer heißt.</summary>
    public string Name => Manifest?.Name ?? Id;

    /// <summary>Im Zweifel fremd.</summary>
    public PackageSource Source => State?.Current?.Source ?? PackageSource.Upload;

    private InstalledVersion Current => State?.Current ?? throw new InvalidOperationException($"Das Modul \"{Id}\" kann nicht laufen.");
}

/// <summary>Findet beim Start, was unter Modules:Directory installiert ist.</summary>
public static class InstalledModules
{
    /// <summary>Was nicht laufen kann, kommt mit Grund zurück und bleibt unverändert liegen.</summary>
    /// <param name="directory">Je Modul ein Ordner. Gibt es ihn nicht, ist nichts installiert.</param>
    /// <param name="tempDirectory">Darin bekommt jedes Modul seinen Ordner für Socket und Zwischendateien.</param>
    /// <param name="protection">Was der Server absperren kann.</param>
    /// <param name="allowUnprotected">Ob hochgeladene Module auch ohne Schutz der Dateien laufen dürfen.</param>
    public static IReadOnlyList<InstalledModule> Load(
        string directory, string tempDirectory, Protection protection, bool allowUnprotected, ILogger logger)
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(Path.GetFullPath(directory));
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Der Ordner {Directory} ist nicht lesbar, installierte Module fehlen", directory);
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
                logger.LogWarning("{Folder} ist kein installiertes Modul und wird übersprungen", folder);
                continue;
            }

            var module = Read(id, folder, Path.Combine(Path.GetFullPath(tempDirectory), id));
            // Entfernt, nur die Daten sind noch da.
            if (module is { Error: null, State.Removed: true })
                continue;
            // Was mit dem Image kam, ist so vertrauenswürdig wie der Kern selbst.
            if (module is { Error: null, Source: PackageSource.Upload, Manifest.Run: not null }
                && !protection.Files && !allowUnprotected)
                module = module with
                {
                    Error = "Dieser Server kann Module nicht abschotten. Module aus fremden Quellen laufen nur mit "
                        + "Modules__AllowUnprotected=true.",
                };
            if (module.Error is not null)
                logger.LogError("Modul {ModuleId} kann nicht laufen: {Error}", id, module.Error);
            else
                logger.LogInformation("Modul {ModuleId} {Version} ist installiert", id, module.Manifest!.Version);
            modules.Add(module);
        }

        var running = modules.Where(module => module is { Error: null, Manifest.Run: not null }).Select(module => module.Id).ToList();
        if (running.Count > 0 && protection is not { Files: true, Network: true, Signals: true })
            logger.LogWarning(
                "Dieser Server schottet Module nur zum Teil ab. Dateien: {Files}, Netz: {Network}, Signale: {Signals}. "
                    + "Betrifft: {Modules}",
                protection.Files, protection.Network, protection.Signals, string.Join(", ", running));
        return modules;
    }

    private static InstalledModule Read(string id, string folder, string temp)
    {
        var module = new InstalledModule(id, folder, temp, null, null, null);
        try
        {
            module = module with { State = PackageState.Read(folder) };
            if (module.State?.Current is not { Version: var version })
                return module.State is { Removed: true } ? module : module with { Error = "Die Installation wurde nicht fertig." };
            var file = Path.Combine(module.PackageFolder, ModuleManifest.FileName);
            if (!File.Exists(file))
                return module with { Error = $"Das Paket der Version {version} fehlt." };

            var manifest = ModuleManifest.Parse(File.ReadAllBytes(file));
            if (manifest.Id != id || manifest.Version.ToString() != version)
                return module with
                {
                    Error = $"Im Paket steht \"{manifest.Id}\" {manifest.Version}, installiert ist \"{id}\" {version}.",
                };
            module = module with { Manifest = manifest };
            var arch = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "amd64" : "arm64";
            return manifest.Arch is { } needed && needed != arch
                ? module with { Error = $"Das Paket läuft nur auf {needed}, dieser Server ist {arch}." }
                : module;
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            return module with { Error = ex.Message };
        }
    }
}
