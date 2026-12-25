using System.Diagnostics;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Processes;

/// <summary>Startet Module mit <c>dotnet</c> als eigene Prozesse.</summary>
public sealed class ProcessLauncher : IModuleLauncher
{
    public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output)
    {
        var module = launch.Module;
        var start = new ProcessStartInfo(DotnetHost.Path)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = module.TempFolder,
        };
        // Nie ein Geheimnis: Argumente kann jeder andere Prozess lesen, auch ein abgeschottetes Modul.
        start.ArgumentList.Add(Path.Combine(module.PackageFolder, module.Manifest!.Run!));
        SetEnvironment(start.Environment, launch);
        return new ModuleProcess(Process.Start(start)!, output);
    }

    private static void SetEnvironment(IDictionary<string, string?> environment, ModuleLaunch launch)
    {
        var module = launch.Module;
        // Die Einstellungen der Toolbox enthalten Geheimnisse und gehen kein Modul etwas an.
        environment.Clear();
        environment[ModuleProtocol.ModeVariable] = launch.Mode;
        environment[ModuleProtocol.SocketVariable] = module.Socket;
        environment[ModuleProtocol.SecretVariable] = launch.Secret;
        environment[ModuleProtocol.DataVariable] = module.DataFolder;
        environment[ModuleProtocol.TempVariable] = module.TempFolder;

        environment["PATH"] = "/usr/bin:/bin";
        environment["HOME"] = module.TempFolder;
        environment["TMPDIR"] = module.TempFolder;
        // Beim Migrieren schreibt SQLite Zwischendateien so groß wie die Daten, dafür ist /tmp zu klein.
        environment["SQLITE_TMPDIR"] = module.DataFolder;
        if (Environment.GetEnvironmentVariable("TZ") is { Length: > 0 } zone)
            environment["TZ"] = zone;
        // 256 MB, als Hexadezimalzahl.
        environment["DOTNET_GCHeapHardLimit"] = "0x10000000";
        // Sonst entstehen Dateien für Diagnosewerkzeuge, und über sie ließe sich der Prozess fremdsteuern.
        environment["DOTNET_EnableDiagnostics"] = "0";
        // Die C-Bibliothek legt sonst je Kern eigene Vorräte an.
        environment["MALLOC_ARENA_MAX"] = "2";
    }

    private sealed class ModuleProcess : IModuleProcess
    {
        private readonly Process _process;

        public ModuleProcess(Process process, ModuleOutput output)
        {
            _process = process;
            _ = ReadAsync(process.StandardOutput, output);
            _ = ReadAsync(process.StandardError, output);
            Exited = WaitAsync();
        }

        public Task<int> Exited { get; }

        public void RequestStop()
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Der Prozess ist schon weg.
            }
        }

        public void Kill() => _process.Kill(entireProcessTree: true);

        private async Task<int> WaitAsync()
        {
            await _process.WaitForExitAsync();
            return _process.ExitCode;
        }

        private static async Task ReadAsync(StreamReader reader, ModuleOutput output)
        {
            try
            {
                await output.ReadAsync(reader);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Mit dem Prozess endet auch seine Ausgabe.
            }
        }
    }
}
