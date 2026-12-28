using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Legt das Testpaket so ab, als wäre es installiert.</summary>
internal static class TestPackages
{
    /// <summary>Die Prüfsumme prüft der Kern beim Start nicht, deshalb steht hier eine feste.</summary>
    public static readonly string Content = new('0', 64);

    public const string FolderName = "1.0.0-000000000000";

    private static string Source => Path.Combine(AppContext.BaseDirectory, "package-src");

    /// <param name="root">Der Ordner aller Module.</param>
    /// <param name="manifest">Ändert module.json.</param>
    /// <param name="complete">Nur mit der Webseite und ohne die Programmdateien, wenn das Modul nicht als eigener Prozess laufen soll.</param>
    public static void Install(
        string root, string id, string source = "image", Action<JsonObject>? manifest = null, bool complete = false)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Source, "module.json")))!.AsObject();
        json["id"] = id;
        manifest?.Invoke(json);
        var package = Path.Combine(root, id, "packages", FolderName);
        Directory.CreateDirectory(package);
        foreach (var file in Directory.GetFiles(complete ? Source : Path.Combine(Source, "web"), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Source, file);
            // Native Bibliotheken anderer Systeme sind groß und hier nutzlos.
            if (relative.Split(Path.DirectorySeparatorChar) is ["runtimes", var system, ..]
                && system != RuntimeInformation.RuntimeIdentifier)
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(package, relative))!);
            File.Copy(file, Path.Combine(package, relative));
        }
        File.WriteAllText(Path.Combine(package, "module.json"), json.ToJsonString());
        File.WriteAllText(Path.Combine(root, id, "state.json"),
            JsonSerializer.Serialize(new { current = new { version = "1.0.0", source, content = Content } }));
    }

    /// <summary>Ein Paket als ZIP, ohne lauffähige Programmdateien.</summary>
    /// <param name="content">Macht zwei Pakete derselben Version verschieden.</param>
    public static string Zip(
        string folder, string id, string version = "1.0.0", int? dataVersion = 1, string content = "",
        Action<JsonObject>? manifest = null)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Source, "module.json")))!.AsObject();
        json["id"] = id;
        json["version"] = version;
        json["dataVersion"] = dataVersion;
        if (dataVersion is null)
            json.Remove("dataVersion");
        json.Remove("cleanupHours");
        manifest?.Invoke(json);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{id}-{version}-{Guid.NewGuid():n}.zip");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in ((string, string)[])
            [("module.json", json.ToJsonString()), ("Toolbox.TestPackage.dll", content), ("web/index.html", "<p>")])
        {
            // Ein Modul nur mit Seite hat keine Programmdateien.
            if (name.EndsWith(".dll") && !json.ContainsKey("run"))
                continue;
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        return file;
    }

    /// <summary>Installiert das ganze Paket und beschreibt es, wie es der Kern täte.</summary>
    public static InstalledModule InstallComplete(string root, string temp, string id, Action<JsonObject>? manifest = null)
    {
        Install(root, id, manifest: manifest, complete: true);
        var folder = Path.Combine(root, id);
        return new InstalledModule(
            id, folder, Path.Combine(temp, id),
            ModuleManifest.Parse(File.ReadAllBytes(Path.Combine(folder, "packages", FolderName, "module.json"))),
            PackageState.Read(folder), null);
    }
}

internal static class TestFiles
{
    public const UnixFileMode Closed = UnixFileMode.None;
    public const UnixFileMode ReadOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserExecute;
    public const UnixFileMode Open = ReadOnlyFolder | UnixFileMode.UserWrite;

    public static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, mode);
    }
}

internal static class TestProcesses
{
    /// <summary>Nimmt das Modul in den Katalog auf und benutzt es.</summary>
    public static Task<ModuleLease> AcquireAsync(
        this ModuleProcesses processes, ModuleCatalog catalog, InstalledModule module, CancellationToken ct)
    {
        catalog.Set(new ModuleEntry { Id = module.Id, Installed = module });
        return processes.AcquireAsync(module.Id, ct);
    }
}
