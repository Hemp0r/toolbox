using System.Runtime.InteropServices;
using System.Text.Json;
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
/// <param name="Manifest">null, wenn es sich nicht lesen ließ; dann steht der Grund in <paramref name="Error"/>.</param>
public sealed record InstalledModule(
    string Id, string Folder, string TempFolder, ModuleManifest? Manifest, PackageSource Source, string? Error)
{
    /// <summary>Für das Modul nur lesbar.</summary>
    public string PackageFolder => Path.Combine(Folder, "packages", Version);

    /// <summary>Was das Modul über sich sagt, vom Kern aufgehoben, damit er es dafür nicht wecken muss.</summary>
    public string DescriptionFile => Path.Combine(Folder, "packages", $"{Version}.json");

    public string DataFolder => Path.Combine(Folder, "data");

    public string Socket => Path.Combine(TempFolder, "module.sock");

    /// <summary>Wie das Modul für Nutzer heißt.</summary>
    public string Name => Manifest?.Name ?? Id;

    private string Version => (Manifest ?? throw new InvalidOperationException($"Das Modul \"{Id}\" kann nicht laufen."))
        .Version.ToString();
}

/// <summary>Findet beim Start, was unter Modules:Directory installiert ist.</summary>
public static class InstalledModules
{
    private const string StateFile = "state.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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
            if (!ModuleCatalog.IsValidId(id) || !File.Exists(Path.Combine(folder, StateFile)))
            {
                logger.LogWarning("{Folder} ist kein installiertes Modul und wird übersprungen", folder);
                continue;
            }

            var module = Read(id, folder, Path.Combine(Path.GetFullPath(tempDirectory), id));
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
        var module = new InstalledModule(id, folder, temp, null, PackageSource.Upload, null);
        try
        {
            var (version, source) = ReadState(folder);
            module = module with { Source = source };
            var file = Path.Combine(folder, "packages", version, ModuleManifest.FileName);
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

    private static (string Version, PackageSource Source) ReadState(string folder)
    {
        State? state;
        try
        {
            state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(Path.Combine(folder, StateFile)), Json);
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{StateFile} ist nicht lesbar.", ex);
        }
        // Genau so geschrieben wie ausgegeben, denn daraus wird ein Pfad.
        if (!Version.TryParse(state?.Version, out var version) || version.Build < 0
            || version.ToString(3) != state.Version)
            throw new PackageException($"In {StateFile} steht keine gültige Version.");
        return (state.Version, state.Source switch
        {
            "image" => PackageSource.Image,
            "upload" => PackageSource.Upload,
            _ => throw new PackageException($"In {StateFile} steht keine gültige Quelle."),
        });
    }

    // Spätere Felder stören nicht: Der Kern schreibt die Datei selbst, vielleicht eine neuere Fassung.
    private sealed record State(string? Version, string? Source);
}
