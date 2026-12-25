using Toolbox.Module;

namespace Toolbox.TestPackage;

// Mit Namensraum, sonst gäbe es in den Tests zwei Klassen namens "Program".
internal static class PackageProgram
{
    // Dasselbe Paket läuft in Tests unter mehreren IDs, sie steht dann nur in module.json.
    private static Task<int> Main() => ModuleProgram.RunAsync(new ProbeModule(
        Environment.GetEnvironmentVariable("TOOLBOX_MODE") is null ? "probe" : ModuleSettings.Read().Id));
}
