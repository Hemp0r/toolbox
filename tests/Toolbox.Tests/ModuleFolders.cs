namespace Toolbox.Tests;

internal static class ModuleFolders
{
    /// <summary>Neuer Modulpfad mit einer Kopie des Testmoduls je Ordnername.</summary>
    public static string CreateRoot(string parent, params string[] folders)
    {
        var root = Path.Combine(parent, Guid.NewGuid().ToString("n"));
        var source = Path.Combine(AppContext.BaseDirectory, "module-src", "Toolbox.TestModule");
        foreach (var folder in folders)
        {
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
