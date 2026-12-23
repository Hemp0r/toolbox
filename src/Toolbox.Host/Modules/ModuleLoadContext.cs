using System.Reflection;
using System.Runtime.Loader;

namespace Toolbox.Host.Modules;

/// <summary>Eigener Kontext je Modul. Gemeinsame Bibliotheken kommen immer aus dem Kern.</summary>
internal sealed class ModuleLoadContext(string mainAssemblyPath)
    : AssemblyLoadContext(Path.GetFileNameWithoutExtension(mainAssemblyPath))
{
    private static readonly string[] SharedPrefixes =
    [
        "Microsoft.AspNetCore.",
        "Microsoft.Extensions.",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw",
    ];

    private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (IsShared(assemblyName.Name!))
            return null;

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? 0 : LoadUnmanagedDllFromPath(path);
    }

    private static bool IsShared(string name) =>
        name == "Toolbox.Abstractions"
        || SharedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
}
