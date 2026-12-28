using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.Module;

namespace Toolbox.Tests;

/// <summary>
/// Lässt Module im Testprozess laufen statt in eigenen: schneller, mit gestellter Uhr. Socket und Protokoll sind echt.
/// </summary>
internal sealed class InProcessLauncher(Func<InstalledModule, IModule> create, TimeProvider time) : IModuleLauncher
{
    /// <summary>Wie oft ein Modul gestartet wurde, ohne "migrate".</summary>
    public int Starts;

    /// <summary>Die größte Zahl zugleich laufender Module.</summary>
    public int MostAtOnce;

    public int Migrations;

    /// <summary>Hält ein Modul mit dieser ID am Anfang auf, bis die Aufgabe erledigt ist.</summary>
    public Dictionary<string, Task> Gates { get; } = [];

    /// <summary>Stellt einen Start anders nach; null heißt: wie sonst.</summary>
    public Func<ModuleLaunch, ModuleOutput, IModuleProcess?>? Replace { get; set; }

    /// <summary>Ersetzt Dienste der Module, nach deren eigenen.</summary>
    public Action<IServiceCollection>? ReplaceServices { get; set; }

    private int _running;

    public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output)
    {
        if (Replace?.Invoke(launch, output) is { } other)
            return other;
        var module = launch.Module;
        var settings = new ModuleSettings(
            module.Id, module.Manifest!.Version.ToString(), module.Manifest.DataVersion, launch.Mode, module.Socket,
            launch.Secret, module.DataFolder, module.TempFolder)
        {
            Settings = launch.Settings, PublicUrl = launch.PublicUrl,
        };
        var app = ModuleHost.Build(create(module), settings, services =>
        {
            services.AddSingleton(time);
            if (OperatingSystem.IsMacOS())
                services.Configure<SocketTransportOptions>(EnlargeBuffer);
            ReplaceServices?.Invoke(services);
        });
        if (launch.Mode == ModuleProtocol.ModeServe)
            Interlocked.Increment(ref Starts);
        else
            Interlocked.Increment(ref Migrations);
        MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _running));
        var process = new InProcess(app, settings, Gates.GetValueOrDefault(module.Id, Task.CompletedTask));
        process.Exited.ContinueWith(_ => Interlocked.Decrement(ref _running), TaskContinuationOptions.ExecuteSynchronously);
        return process;
    }

    /// <summary>
    /// Ein Unix-Socket fasst auf dem Mac nur 8 KB, unter Linux, wo die Toolbox läuft, gut 200. Mit 8 KB kommt eine Antwort von 30 MB
    /// in 3700 Stücken an und jedes wartet auf das vorige: auf einem ausgelasteten Rechner 10 Sekunden statt einer.
    /// </summary>
    private static void EnlargeBuffer(SocketTransportOptions options)
    {
        var create = options.CreateBoundListenSocket;
        options.CreateBoundListenSocket = endpoint =>
        {
            var socket = create(endpoint);
            // Jede angenommene Verbindung erbt ihn.
            socket.SendBufferSize = 212_992;
            return socket;
        };
    }

    private sealed class InProcess : IModuleProcess
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _kill = new();

        public InProcess(WebApplication app, ModuleSettings settings, Task gate)
            => Exited = Task.Run(() => RunAsync(app, settings, gate));

        public Task<int> Exited { get; }

        public void RequestStop() => _stop.Cancel();

        public void Kill()
        {
            _kill.Cancel();
            _stop.Cancel();
        }

        private async Task<int> RunAsync(WebApplication app, ModuleSettings settings, Task gate)
        {
            await using (app)
            {
                await Task.WhenAny(gate, Task.Delay(Timeout.Infinite, _stop.Token));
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
