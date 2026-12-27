using System.Diagnostics;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>Startet Module mit <c>dotnet</c> als eigene Prozesse, abgeschottet durch den Starter.</summary>
public sealed class ProcessLauncher(ProcessStarter starter) : IModuleLauncher
{
    public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output)
    {
        var module = launch.Module;
        var start = new ProcessStartInfo(starter.Path ?? DotnetHost.Path)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = module.TempFolder,
        };
        if (starter.Path is not null)
            AddProtection(start.ArgumentList, module);
        // Nie ein Geheimnis: Argumente kann jeder andere Prozess lesen, auch ein abgeschottetes Modul.
        start.ArgumentList.Add(Path.Combine(module.PackageFolder, module.Manifest!.Run!));
        SetEnvironment(start.Environment, launch);
        return new ModuleProcess(Process.Start(start)!, output);
    }

    private void AddProtection(ICollection<string> arguments, InstalledModule module)
    {
        // Ob es dann überhaupt laufen darf, steht schon fest, siehe InstalledModules.
        if (!starter.Protection.Files)
            arguments.Add("--unprotected");
        if (module.Manifest!.Network)
            arguments.Add("--network");
        foreach (var argument in (string[])
            [
                "--package", module.PackageFolder, "--write", module.DataFolder, "--write", module.TempFolder,
                "--", DotnetHost.Path,
            ])
            arguments.Add(argument);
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
        if (launch.Settings.Count > 0)
            environment[ModuleProtocol.SettingsVariable] = JsonSerializer.Serialize(launch.Settings);
        if (launch.PublicUrl is { } url)
            environment[ModuleProtocol.PublicUrlVariable] = url;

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
