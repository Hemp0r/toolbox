using System.Reflection;
using System.Runtime.Loader;

namespace Toolbox.Host.Modules;

/// <summary>
/// Eigener Kontext je Modul. Gemeinsame Bibliotheken kommen aus dem Kern, sofern er sie hat.
/// </summary>
internal sealed class ModuleLoadContext(string mainAssemblyPath)
    : AssemblyLoadContext(Path.GetFileNameWithoutExtension(mainAssemblyPath))
{
    private static readonly string[] SharedPrefixes =
    [
        "Microsoft.AspNetCore.",
        "Microsoft.Extensions.",
        "Microsoft.OpenApi",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw",
    ];

    private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Der Vertrag kommt nie aus dem Modulordner, sonst passen die Typen nicht zum Kern.
        if (assemblyName.Name is "Toolbox.Abstractions" or "Toolbox.Texts")
            return null;

        if (IsShared(assemblyName.Name!) && LoadFromKernel(assemblyName) is { } shared)
            return shared;

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? 0 : LoadUnmanagedDllFromPath(path);
    }

    private static bool IsShared(string name) =>
        SharedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <returns>null, wenn der Kern die Bibliothek gar nicht hat.</returns>
    private Assembly? LoadFromKernel(AssemblyName requested)
    {
        try
        {
            return Default.LoadFromAssemblyName(requested);
        }
        catch (FileNotFoundException ex)
        {
            // Dieselbe Ausnahme kommt auch bei zu alter Version im Kern.
            Assembly kernel;
            try
            {
                kernel = Default.LoadFromAssemblyName(new AssemblyName(requested.Name!));
            }
            catch (FileNotFoundException)
            {
                return null;
            }

            throw new FileLoadException(
                $"Modul {Name} verlangt {requested.Name} {requested.Version}. "
                + $"Der Kern liefert {kernel.GetName().Version}.",
                ex);
        }
    }
}
