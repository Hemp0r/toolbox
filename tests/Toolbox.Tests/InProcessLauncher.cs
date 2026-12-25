using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.Host.Processes;
using Toolbox.Module;

namespace Toolbox.Tests;

/// <summary>
/// Lässt Module im Testprozess laufen statt in eigenen: schneller, mit gestellter Uhr. Socket und Protokoll sind echt.
/// </summary>
internal sealed class InProcessLauncher(Func<string, IModule> create, TimeProvider time) : IModuleLauncher
{
    /// <summary>Wie oft ein Modul gestartet wurde, ohne "migrate".</summary>
    public int Starts;

    public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output)
    {
        var module = launch.Module;
        var settings = new ModuleSettings(
            module.Id, module.Manifest!.Version.ToString(), module.Manifest.DataVersion, launch.Mode, module.Socket,
            launch.Secret, module.DataFolder, module.TempFolder);
        var app = ModuleHost.Build(create(module.Id), settings, services => services.AddSingleton(time));
        if (launch.Mode == ModuleProtocol.ModeServe)
            Interlocked.Increment(ref Starts);
        return new InProcess(app, settings);
    }

    private sealed class InProcess : IModuleProcess
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _kill = new();

        public InProcess(WebApplication app, ModuleSettings settings) => Exited = Task.Run(() => RunAsync(app, settings));

        public Task<int> Exited { get; }

        public void RequestStop() => _stop.Cancel();

        public void Kill()
        {
            _kill.Cancel();
            _stop.Cancel();
        }

        private async Task<int> RunAsync(WebApplication app, ModuleSettings settings)
        {
            await using (app)
            {
                if (settings.Mode == ModuleProtocol.ModeMigrate)
                {
                    await ModuleHost.MigrateAsync(app, settings.DataVersion!.Value, CancellationToken.None);
                    return 0;
                }
                await app.StartAsync();
                await Task.Delay(Timeout.Infinite, _stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                await app.StopAsync(_kill.Token);
                using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    app.Services.GetRequiredService<ToolboxDatabase>().ConnectionString))
                    Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
                return 0;
            }
        }
    }
}
