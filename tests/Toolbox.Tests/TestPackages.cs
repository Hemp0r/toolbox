using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Legt das Testpaket so ab, als wäre es installiert.</summary>
internal static class TestPackages
{
    private static string Source => Path.Combine(AppContext.BaseDirectory, "package-src");

    /// <param name="root">Der Ordner aller Module.</param>
    /// <param name="manifest">Ändert module.json.</param>
    /// <param name="complete">Ohne die Programmdateien, wenn das Modul nicht als eigener Prozess laufen soll.</param>
    public static void Install(
        string root, string id, string source = "image", Action<JsonObject>? manifest = null, bool complete = false)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Source, "module.json")))!.AsObject();
        json["id"] = id;
        manifest?.Invoke(json);
        var package = Path.Combine(root, id, "packages", "1.0.0");
        Directory.CreateDirectory(package);
        foreach (var file in complete ? Directory.GetFiles(Source, "*", SearchOption.AllDirectories) : [])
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
            JsonSerializer.Serialize(new { version = "1.0.0", source }));
    }

    /// <summary>Installiert das ganze Paket und beschreibt es, wie es der Kern täte.</summary>
    public static InstalledModule InstallComplete(string root, string temp, string id)
    {
        Install(root, id, complete: true);
        var folder = Path.Combine(root, id);
        return new InstalledModule(
            id, folder, Path.Combine(temp, id),
            ModuleManifest.Parse(File.ReadAllBytes(Path.Combine(folder, "packages", "1.0.0", "module.json"))),
            PackageSource.Image, null);
    }
}
