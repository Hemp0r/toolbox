using System.Runtime.InteropServices;

namespace Toolbox.Tests;

/// <summary>Ein Ordner ohne Leserecht. Nur unter Unix, und nicht als root.</summary>
internal sealed class UnreadableFolder : IDisposable
{
    public UnreadableFolder()
    {
        Path = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path, UnixFileMode.None);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(Path, recursive: true);
    }
}

internal static class ModuleFolders
{
    /// <summary>
    /// Neuer Modulpfad mit einem Modul je Ordnername: die IDs echter Module, alles andere ist das Testmodul.
    /// </summary>
    public static string CreateRoot(string parent, params string[] folders)
    {
        var root = Path.Combine(parent, Guid.NewGuid().ToString("n"));
        foreach (var folder in folders)
        {
            var project = folder switch
            {
                "snippets" => "Toolbox.Snippets",
                "bilder" => "Toolbox.Bilder",
                "dateien" => "Toolbox.Dateien",
                _ => "Toolbox.TestModule",
            };
            var source = Path.Combine(AppContext.BaseDirectory, "module-src", project);
            var target = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                // Native Bibliotheken anderer Systeme sind groß und hier nutzlos.
                if (relative.Split(Path.DirectorySeparatorChar) is ["runtimes", var system, ..]
                    && system != RuntimeInformation.RuntimeIdentifier)
                    continue;
                var copy = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }
        return root;
    }
}
