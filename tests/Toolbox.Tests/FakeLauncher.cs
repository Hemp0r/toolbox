using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Wie sich ein gestellter Prozess verhält.</summary>
internal enum Behavior
{
    Ready,
    NeverReady,
    ExitsAtOnce,
    WrongId,
    WrongVersion,
    LongVersion,
    HangsOnStop,

    /// <summary>Endet auch nicht, wenn der Kern ihn hart beendet.</summary>
    NeverEnds,
}

/// <summary>Stellt Prozesse nach, die nur "/_toolbox/info" beantworten. "migrate" schreibt nur die dataVersion.</summary>
internal sealed class FakeLauncher : IModuleLauncher
{
    private readonly ConcurrentQueue<FakeProcess> _started = new();

    /// <summary>Für den n-ten Start, gezählt ab 0; danach gilt der letzte Eintrag weiter.</summary>
    public Behavior[] Behaviors { get; set; } = [Behavior.Ready];

    /// <summary>Solange nicht erledigt, wird kein Prozess bereit.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public int MigrateExitCode { get; set; }

    /// <summary>Solange nicht erledigt, wird keine Einrichtung der Daten fertig.</summary>
    public Task MigrateGate { get; set; } = Task.CompletedTask;

    /// <summary>Was "migrate" mit den Daten anstellt, bevor es endet.</summary>
    public Action<InstalledModule>? BeforeMigrateEnds { get; set; }

    /// <summary>Als scheiterte das Beenden selbst, etwa am Betriebssystem.</summary>
    public bool StopThrows { get; set; }

    public IReadOnlyList<FakeProcess> Served => [.. _started.Where(p => p.Launch.Mode == "serve")];

    public IReadOnlyList<FakeProcess> Migrated => [.. _started.Where(p => p.Launch.Mode == "migrate")];

    /// <summary>Die größte Zahl gleichzeitig laufender Prozesse eines Moduls.</summary>
    public int MostAtOnce { get; private set; }

    public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output)
    {
        var process = new FakeProcess(this, launch, Behaviors[Math.Min(Served.Count, Behaviors.Length - 1)]);
        _started.Enqueue(process);
        MostAtOnce = Math.Max(MostAtOnce,
            _started.Count(p => p.Launch.Module.Id == launch.Module.Id && !p.Exited.IsCompleted));
        process.Begin();
        return process;
    }
}

internal sealed class FakeProcess(FakeLauncher owner, ModuleLaunch launch, Behavior behavior) : IModuleProcess
{
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebApplication? _app;

    public ModuleLaunch Launch => launch;

    public bool StopRequested { get; private set; }

    public bool Killed { get; private set; }

    public Task<int> Exited => _exited.Task;

    /// <summary>Als wäre der Prozess abgestürzt.</summary>
    public void Crash() => _ = EndAsync(139);

    public void RequestStop()
    {
        StopRequested = true;
        if (owner.StopThrows)
        {
            _ = EndAsync(0);
            throw new InvalidOperationException("Testfehler beim Beenden");
        }
        if (behavior is not (Behavior.HangsOnStop or Behavior.NeverEnds))
            _ = EndAsync(0);
    }

    public void Kill()
    {
        Killed = true;
        if (behavior != Behavior.NeverEnds)
            _ = EndAsync(137);
    }

    public void Begin()
    {
        if (launch.Mode == "migrate")
        {
            _ = MigrateAsync();
        }
        else if (behavior == Behavior.ExitsAtOnce)
        {
            _exited.TrySetResult(1);
        }
        else if (behavior != Behavior.NeverReady)
        {
            _ = ListenAsync();
        }
    }

    private async Task MigrateAsync()
    {
        await owner.MigrateGate;
        owner.BeforeMigrateEnds?.Invoke(launch.Module);
        if (owner.MigrateExitCode == 0)
            WriteVersion(launch.Module.DataFolder, launch.Module.Manifest!.DataVersion!.Value);
        _exited.TrySetResult(owner.MigrateExitCode);
    }

    public static void WriteVersion(string folder, int version)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(folder, "module.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"CREATE TABLE IF NOT EXISTS x(y); PRAGMA user_version={version}";
        command.ExecuteNonQuery();
    }

    private async Task ListenAsync()
    {
        await owner.Gate;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k => k.ListenUnixSocket(launch.Module.Socket));
        var app = builder.Build();
        var info = new ModuleInfo(
            behavior == Behavior.WrongId ? "andere" : launch.Module.Id,
            behavior == Behavior.WrongVersion ? "9.9.9" : behavior == Behavior.LongVersion ? new string('9', 50_000) + "\n" : launch.Module.Manifest!.Version.ToString(), []);
        app.Run(context => context.Request.Headers["Toolbox-Secret"] == launch.Secret
            ? context.Response.WriteAsJsonAsync(info)
            : Task.FromResult(context.Response.StatusCode = 403));
        _app = app;
        await app.StartAsync();
    }

    private async Task EndAsync(int code)
    {
        if (_app is { } app)
        {
            _app = null;
            await app.StopAsync(new CancellationToken(canceled: true));
            await app.DisposeAsync();
        }
        _exited.TrySetResult(code);
    }
}
