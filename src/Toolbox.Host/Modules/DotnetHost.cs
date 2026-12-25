using System.Runtime.InteropServices;

namespace Toolbox.Host.Modules;

internal static class DotnetHost
{
    // Nicht Environment.ProcessPath: das kann auch ein eigenes Programm sein, etwa in den Tests.
    public static string Path { get; } = System.IO.Path.GetFullPath(System.IO.Path.Combine(
        RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
}
