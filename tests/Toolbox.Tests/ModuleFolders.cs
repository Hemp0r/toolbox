namespace Toolbox.Tests;

internal static class ModuleFolders
{
    /// <summary>
    /// Neuer Modulpfad mit einem Modul je Ordnername: "snippets" ist das echte Modul, alles andere das Testmodul.
    /// </summary>
    public static string CreateRoot(string parent, params string[] folders)
    {
        var root = Path.Combine(parent, Guid.NewGuid().ToString("n"));
        foreach (var folder in folders)
        {
            var project = folder == "snippets" ? "Toolbox.Snippets" : "Toolbox.TestModule";
            var source = Path.Combine(AppContext.BaseDirectory, "module-src", project);
            var target = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }
        return root;
    }
}
