using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Abstractions;

namespace Toolbox.Tests;

/// <summary>Die Module, die mit der Toolbox kommen: installiert wie vom Kern, aber lauffähig auch im Testprozess.</summary>
internal static class PackageModules
{
    private static string Source(string id) => Path.Combine(AppContext.BaseDirectory, "package-modules", id);

    public static bool Contains(string id) => File.Exists(Path.Combine(Source(id), "module.json"));

    public static string Version(string id) => Manifest(id)["version"]!.GetValue<string>();

    /// <summary>Das Modul selbst, aus der Assembly, die in "run" steht.</summary>
    public static IModule Create(string id)
        => (IModule)Activator.CreateInstance(
            Assembly.LoadFrom(Path.Combine(Source(id), Manifest(id)["run"]!.GetValue<string>())).GetExportedTypes()
                .Single(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IModule))))!;

    /// <param name="root">Der Ordner aller Module.</param>
    /// <param name="complete">
    /// Mit den Programmdateien, für einen eigenen Prozess. Sonst nur die Webseite, und ohne "cleanupHours": Das Aufräumen
    /// weckte das Modul nebenbei.
    /// </param>
    public static void Install(string root, string id, bool complete = false)
    {
        var manifest = Manifest(id);
        if (!complete)
            manifest.Remove("cleanupHours");
        var version = Version(id);
        var package = Directory.CreateDirectory(
            Path.Combine(root, id, "packages", $"{version}-{TestPackages.Content[..12]}")).FullName;
        foreach (var file in Directory.GetFiles(Source(id), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Source(id), file);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            // Der Build legt auch für ein Modul nur mit Seite eine leere DLL hin, im Paket ist sie nicht.
            if (manifest["run"] is null && parts[0] != "web")
                continue;
            // Native Bibliotheken anderer Systeme sind groß und hier nutzlos.
            if (parts is ["runtimes", var system, ..] ? !complete || system != RuntimeInformation.RuntimeIdentifier
                : !complete && parts[0] != "web")
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(package, relative))!);
            File.Copy(file, Path.Combine(package, relative), overwrite: true);
        }
        File.WriteAllText(Path.Combine(package, "module.json"), manifest.ToJsonString());
        File.WriteAllText(Path.Combine(root, id, "state.json"), JsonSerializer.Serialize(
            new { current = new { version, source = "image", content = TestPackages.Content } }));
    }

    /// <summary>Das Paket, wie es im Image liegt, ohne lauffähige Programmdateien.</summary>
    /// <param name="version">Statt der aus module.json.</param>
    public static string Zip(string folder, string id, string? version = null)
    {
        Directory.CreateDirectory(folder);
        var manifest = Manifest(id);
        manifest.Remove("cleanupHours");
        if (version is not null)
            manifest["version"] = version;
        var file = Path.Combine(folder, $"{id}.zip");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var page in Directory.GetFiles(Path.Combine(Source(id), "web"), "*", SearchOption.AllDirectories))
            zip.CreateEntryFromFile(page, Path.GetRelativePath(Source(id), page).Replace(Path.DirectorySeparatorChar, '/'));
        if (manifest["run"] is { } run)
            zip.CreateEntry(run.GetValue<string>());
        using var writer = new StreamWriter(zip.CreateEntry("module.json").Open());
        writer.Write(manifest.ToJsonString());
        return file;
    }

    private static JsonObject Manifest(string id)
        => JsonNode.Parse(File.ReadAllText(Path.Combine(Source(id), "module.json")))!.AsObject();
}
