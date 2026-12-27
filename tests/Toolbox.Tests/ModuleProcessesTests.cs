using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

public sealed class ModuleProcessesTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeLauncher _launcher = new();
    private readonly WarningLog _log = new();
    private readonly ModuleProcesses _processes;

    private readonly ModuleCatalog _catalog = ModuleCatalog.Load([], [], [], NullLogger.Instance);

    public ModuleProcessesTests()
        => _processes = new ModuleProcesses(_catalog, _launcher, new ModuleBackups(Path.Combine(_folder, "b"), TimeProvider.System), _clock, _log);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _launcher.Served)
            process.Crash();
        await _processes.StopAsync(CancellationToken.None);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Concurrent_calls_share_one_start()
    {
        var module = Module();
        var leases = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Acquire(module, Ct)));
        Assert.Single(_launcher.Served);
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
        foreach (var lease in leases)
            lease.Dispose();
    }

    [Fact]
    public async Task First_caller_leaving_does_not_cancel_the_start()
    {
        var gate = new TaskCompletionSource();
        _launcher.Gate = gate.Task;
        using var first = new CancellationTokenSource();
        var leaving = Acquire(Module(), first.Token);
        var staying = Acquire(Module(), Ct);
        await Until(() => _launcher.Served.Count == 1);
        Assert.Equal(ModuleState.Starting, _processes.StateOf("a"));

        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        gate.SetResult();

        (await staying).Dispose();
        Assert.Single(_launcher.Served);
    }

    [Fact]
    public async Task Sleeps_after_ten_minutes_without_a_call()
    {
        (await Acquire(Module(), Ct)).Dispose();
        _clock.Advance(TimeSpan.FromMinutes(5));
        // Ein weiterer Aufruf fängt die Zeit von vorn an.
        (await Acquire(Module(), Ct)).Dispose();
        _clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        Assert.False(_launcher.Served[0].StopRequested);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => _launcher.Served[0].Exited.IsCompleted);
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));
        Assert.False(_launcher.Served[0].Killed);
    }

    [Fact]
    public async Task Open_call_keeps_the_module_awake()
    {
        using (await Acquire(Module(), Ct))
        {
            (await Acquire(Module(), Ct)).Dispose();
            _clock.Advance(TimeSpan.FromHours(1));
            Assert.False(_launcher.Served[0].StopRequested);
        }
        _clock.Advance(TimeSpan.FromMinutes(10));
        await Until(() => _launcher.Served[0].Exited.IsCompleted);
    }

    [Fact]
    public async Task Call_during_the_stop_waits_for_the_restart()
    {
        _launcher.Behaviors = [Behavior.HangsOnStop, Behavior.Ready];
        (await Acquire(Module(), Ct)).Dispose();
        _clock.Advance(TimeSpan.FromMinutes(10));
        await Until(() => _launcher.Served[0].StopRequested);

        var call = Acquire(Module(), Ct);
        await Task.Delay(100, Ct);
        Assert.False(call.IsCompleted);
        Assert.Single(_launcher.Served);

        _clock.Advance(TimeSpan.FromSeconds(10));
        (await call).Dispose();
        Assert.True(_launcher.Served[0].Killed);
        Assert.Equal(2, _launcher.Served.Count);
        Assert.Equal(1, _launcher.MostAtOnce);
    }

    [Fact]
    public async Task Broken_after_three_failed_starts()
    {
        _launcher.Behaviors = [Behavior.ExitsAtOnce, Behavior.ExitsAtOnce, Behavior.ExitsAtOnce, Behavior.ExitsAtOnce, Behavior.Ready];
        for (var i = 0; i < 3; i++)
        {
            Assert.NotEqual(ModuleState.Broken, _processes.StateOf("a"));
            Assert.Equal(503, (await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct))).Status);
        }
        Assert.Equal(ModuleState.Broken, _processes.StateOf("a"));
        Assert.Contains("Code 1", _processes.ErrorOf("a")?.ToString());

        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        Assert.Equal(3, _launcher.Served.Count);

        // Nach einer Minute genau ein Versuch, dann wieder eine Minute Ruhe.
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        Assert.Equal(4, _launcher.Served.Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        (await Acquire(Module(), Ct)).Dispose();
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
        Assert.Null(_processes.ErrorOf("a")?.ToString());
    }

    [Fact]
    public async Task Good_start_resets_the_count()
    {
        _launcher.Behaviors =
            [Behavior.ExitsAtOnce, Behavior.ExitsAtOnce, Behavior.Ready, Behavior.ExitsAtOnce, Behavior.ExitsAtOnce];
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        (await Acquire(Module(), Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        Assert.NotEqual(ModuleState.Broken, _processes.StateOf("a"));
    }

    [Fact]
    public async Task Crash_after_a_good_start_is_no_failed_start()
    {
        for (var i = 0; i < 5; i++)
        {
            (await Acquire(Module(), Ct)).Dispose();
            _launcher.Served[i].Crash();
            await _launcher.Served[i].Exited;
        }
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));
        Assert.Equal(5, _launcher.Served.Count);
    }

    [Theory]
    [InlineData(Behavior.WrongId)]
    [InlineData(Behavior.WrongVersion)]
    [InlineData(Behavior.NeverReady)]
    internal async Task Not_ready_as_expected_is_a_failed_start(Behavior behavior)
    {
        _launcher.Behaviors = [behavior];
        var call = Acquire(Module(), Ct);
        await Until(() => _launcher.Served.Count == 1);
        if (behavior == Behavior.NeverReady)
        {
            _clock.Advance(TimeSpan.FromSeconds(19));
            await Task.Delay(100, Ct);
            Assert.False(call.IsCompleted);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(503, (await Assert.ThrowsAsync<RejectedException>(() => call)).Status);
        Assert.True(_launcher.Served[0].Killed);
        Assert.NotNull(_processes.ErrorOf("a")?.ToString());
    }

    [Fact]
    public async Task Every_start_has_a_new_secret_and_an_empty_temp_folder()
    {
        var module = Module();
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "fremd")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "wichtig"), "", Ct);
        (await Acquire(module, Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        Directory.CreateSymbolicLink(Path.Combine(module.TempFolder, "link"), outside);

        (await Acquire(module, Ct)).Dispose();

        Assert.False(Path.Exists(Path.Combine(module.TempFolder, "link")));
        Assert.True(File.Exists(Path.Combine(outside, "wichtig")));
        var secrets = _launcher.Served.Select(p => p.Launch.Secret).ToList();
        Assert.All(secrets, secret => Assert.Equal(32, Convert.FromHexString(secret).Length));
        Assert.Equal(2, secrets.Distinct().Count());
    }

    [Fact]
    public async Task First_start_migrates()
    {
        var module = Module(dataVersion: 2);
        (await Acquire(module, Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        (await Acquire(module, Ct)).Dispose();

        Assert.Single(_launcher.Migrated);
        Assert.Equal(2, _launcher.Served.Count);
    }

    [Fact]
    public async Task Failed_migration_is_a_failed_start()
    {
        _launcher.MigrateExitCode = 1;
        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(dataVersion: 1), Ct));
        Assert.Empty(_launcher.Served);
        Assert.Contains("Code 1", _processes.ErrorOf("a")?.ToString());
    }

    [Fact]
    public async Task Other_data_version_does_not_start()
    {
        var module = Module(dataVersion: 2);
        Directory.CreateDirectory(module.DataFolder);
        FakeProcess.WriteVersion(module.DataFolder, 3);

        await Assert.ThrowsAsync<RejectedException>(() => Acquire(module, Ct));

        Assert.Equal("Die Daten sind auf Stand 3, das Modul erwartet 2.", _processes.ErrorOf("a")?.ToString());
        Assert.Empty(_launcher.Served);
        Assert.Empty(_launcher.Migrated);
    }

    [Fact]
    public async Task Linked_database_does_not_start()
    {
        var module = Module(dataVersion: 1);
        Directory.CreateDirectory(module.DataFolder);
        FakeProcess.WriteVersion(_folder, 1);
        File.CreateSymbolicLink(Path.Combine(module.DataFolder, "module.db"), Path.Combine(_folder, "module.db"));

        await Assert.ThrowsAsync<RejectedException>(() => Acquire(module, Ct));

        Assert.Contains("module.db", _processes.ErrorOf("a")?.ToString());
        Assert.Empty(_launcher.Served);
    }

    [Fact]
    public async Task Broken_database_does_not_start()
    {
        var module = Module(dataVersion: 1);
        Directory.CreateDirectory(module.DataFolder);
        await File.WriteAllTextAsync(Path.Combine(module.DataFolder, "module.db"), new string('x', 200), Ct);

        await Assert.ThrowsAsync<RejectedException>(() => Acquire(module, Ct));

        Assert.Contains("module.db", _processes.ErrorOf("a")?.ToString());
    }

    [Fact]
    public async Task Waiting_ends_after_thirty_seconds_but_the_start_goes_on()
    {
        var gate = new TaskCompletionSource();
        _launcher.MigrateGate = gate.Task;
        var module = Module(dataVersion: 1);
        var call = Acquire(module, Ct);
        await Until(() => _launcher.Migrated.Count == 1);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(100, Ct);
        Assert.False(call.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(503, (await Assert.ThrowsAsync<RejectedException>(() => call)).Status);
        Assert.Equal(ModuleState.Starting, _processes.StateOf("a"));

        gate.SetResult();
        (await Acquire(module, Ct)).Dispose();
        Assert.Single(_launcher.Migrated);
        Assert.Single(_launcher.Served);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_setup_is_repeated(bool empty)
    {
        var module = Module(dataVersion: 2);
        Directory.CreateDirectory(module.DataFolder);
        // Das Modul legt die Datei zuerst an und trägt den Stand zuletzt ein. Dazwischen endete es.
        if (empty)
            await File.WriteAllBytesAsync(Path.Combine(module.DataFolder, "module.db"), [], Ct);
        else
            FakeProcess.WriteVersion(module.DataFolder, 0);

        (await Acquire(module, Ct)).Dispose();

        Assert.Single(_launcher.Migrated);
    }

    [Fact]
    public async Task Error_while_stopping_does_not_block_the_next_start()
    {
        _launcher.StopThrows = true;
        (await Acquire(Module(), Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        await _launcher.Served[0].Exited;

        (await Acquire(Module(), Ct)).Dispose();
        Assert.Equal(2, _launcher.Served.Count);
        _launcher.StopThrows = false;
    }

    [Fact]
    public async Task Shutdown_stops_all_at_once()
    {
        _launcher.Behaviors = [Behavior.HangsOnStop];
        foreach (var id in (string[])["a", "b", "c"])
            (await Acquire(Module(id), Ct)).Dispose();

        var stop = _processes.StopAsync(Ct);
        await Until(() => _launcher.Served.All(p => p.StopRequested));
        _clock.Advance(TimeSpan.FromSeconds(10));
        await stop;

        Assert.All(_launcher.Served, p => Assert.True(p.Killed));
        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        Assert.Equal(3, _launcher.Served.Count);
    }

    [Fact]
    public async Task Shutdown_during_a_start_leaves_no_process()
    {
        _launcher.Behaviors = [Behavior.NeverReady];
        var call = Acquire(Module(), Ct);
        await Until(() => _launcher.Served.Count == 1);

        await _processes.StopAsync(Ct);

        await Assert.ThrowsAsync<RejectedException>(() => call);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);
    }

    [Fact]
    public async Task Long_answer_does_not_reach_the_log()
    {
        _launcher.Behaviors = [Behavior.LongVersion];
        await Assert.ThrowsAsync<RejectedException>(() => Acquire(Module(), Ct));
        var error = _processes.ErrorOf("a")!;
        Assert.Contains("999", error.ToString());
        Assert.InRange(error.ToString().Length, 0, 300);
    }

    [Fact]
    public async Task Module_goes_back_to_sleep_when_nobody_else_used_it()
    {
        var lease = await Acquire(Module(), Ct);
        await _processes.SleepAgainAsync(lease);
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));

        lease = await Acquire(Module(), Ct);
        (await Acquire(Module(), Ct)).Dispose();
        await _processes.SleepAgainAsync(lease);
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
    }

    [Fact]
    public async Task Idle_modules_sleep_before_a_heavy_job()
    {
        foreach (var id in (string[])["a", "b", "c"])
            (await Acquire(Module(id), Ct)).Dispose();

        using (await Turn(768).EnterAsync("a", Ct))
        {
            Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
            Assert.Equal(ModuleState.Asleep, _processes.StateOf("b"));
            Assert.Equal(ModuleState.Asleep, _processes.StateOf("c"));
            // Der Speicher ist schon frei, nicht erst bald.
            Assert.Equal(2, _launcher.Served.Count(p => p.Exited.IsCompleted));
        }

        // Rechnet ein Modul im Kern, bleibt keines wach.
        using (await Turn(768).EnterAsync(null, Ct))
            Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));
        Assert.DoesNotContain(_launcher.Served, p => p.Killed);
    }

    [Fact]
    public async Task A_module_with_an_open_request_stays_awake()
    {
        using var open = await Acquire(Module("b"), Ct);
        (await Acquire(Module("b"), Ct)).Dispose();

        (await Turn(768).EnterAsync("a", Ct)).Dispose();

        Assert.Equal(ModuleState.Running, _processes.StateOf("b"));
        Assert.False(_launcher.Served[0].StopRequested);
    }

    [Fact]
    public async Task With_enough_memory_all_modules_stay_awake()
    {
        (await Acquire(Module("b"), Ct)).Dispose();
        (await Turn(8192).EnterAsync("a", Ct)).Dispose();
        Assert.Equal(ModuleState.Running, _processes.StateOf("b"));
    }

    [Fact]
    public async Task Without_a_known_limit_memory_counts_as_scarce()
    {
        (await Acquire(Module("b"), Ct)).Dispose();
        (await Turn(null).EnterAsync("a", Ct)).Dispose();
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("b"));
    }

    [Fact]
    public async Task A_request_while_falling_asleep_gets_a_new_process()
    {
        _launcher.Behaviors = [Behavior.HangsOnStop, Behavior.Ready];
        (await Acquire(Module("b"), Ct)).Dispose();
        var turn = Turn(768).EnterAsync("a", Ct);
        await Until(() => _launcher.Served[0].StopRequested);
        var call = Acquire(Module("b"), Ct);
        await Task.Delay(100, Ct);
        Assert.False(turn.IsCompleted);
        Assert.False(call.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(10));
        (await turn).Dispose();
        (await call).Dispose();
        Assert.Equal(2, _launcher.Served.Count);
        Assert.Equal(1, _launcher.MostAtOnce);
    }

    [Fact]
    public async Task Leaving_while_modules_fall_asleep_gives_the_turn_back()
    {
        _launcher.Behaviors = [Behavior.HangsOnStop];
        (await Acquire(Module("b"), Ct)).Dispose();
        var turns = Turn(768);
        using var leave = new CancellationTokenSource();
        var leaving = turns.EnterAsync("a", leave.Token);
        await Until(() => _launcher.Served[0].StopRequested);
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);

        // Auch der Nächste wartet, bis der Speicher wirklich frei ist.
        var next = turns.EnterAsync("a", Ct);
        await Task.Delay(100, Ct);
        Assert.False(next.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(10));
        (await next).Dispose();
    }

    /// <summary>Etwa ein Prozess, der im Kern von Linux feststeckt. Er darf nicht alle schweren Aufgaben mitreißen.</summary>
    [Fact]
    public async Task A_module_that_never_ends_does_not_keep_the_turn()
    {
        _launcher.Behaviors = [Behavior.NeverEnds];
        (await Acquire(Module("b"), Ct)).Dispose();
        var turns = Turn(768);
        var turn = turns.EnterAsync("a", Ct);
        await Until(() => _launcher.Served[0].StopRequested);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await Until(() => _launcher.Served[0].Killed);
        _clock.Advance(TimeSpan.FromSeconds(4));
        await Task.Delay(100, Ct);
        Assert.False(turn.IsCompleted);
        Assert.Empty(_log.Lines);

        _clock.Advance(TimeSpan.FromSeconds(1));
        (await turn.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Dispose();
        Assert.StartsWith("Modules b do not end", Assert.Single(_log.Lines));

        // Die Zeit hat es schon gehabt. Sonst kostete es jede weitere Aufgabe wieder 15 Sekunden.
        (await turns.EnterAsync("a", Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct)).Dispose();
        _launcher.Served[0].Crash();
    }

    /// <summary>
    /// Der Zwischenordner liegt im Arbeitsspeicher und ist für alle Module zusammen klein. Stirbt ein Modul mitten in einer schweren
    /// Aufgabe, räumt sie ihre Dateien nicht selbst weg.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Files_of_a_heavy_job_go_with_the_process(bool crash)
    {
        var module = Module();
        (await Acquire(module, Ct)).Dispose();
        var left = Directory.CreateDirectory(Path.Combine(module.TempFolder, "toolbox-aufgabe-abc"));
        await File.WriteAllTextAsync(Path.Combine(left.FullName, "datei"), "x", Ct);
        var other = Path.Combine(module.TempFolder, "anderes");
        await File.WriteAllTextAsync(other, "x", Ct);

        if (crash)
            _launcher.Served[0].Crash();
        else
            await _processes.StopAsync("a", Ct);

        await Until(() => !Directory.Exists(left.FullName));
        Assert.True(File.Exists(other));
    }

    /// <summary>Sonst träfe das Löschen den neuen Prozess, der gerade selbst eine Aufgabe beginnt.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_next_start_waits_until_the_files_are_gone(bool crash)
    {
        var module = Module();
        (await Acquire(module, Ct)).Dispose();
        Directory.CreateDirectory(Path.Combine(module.TempFolder, "toolbox-aufgabe-abc"));
        using var deleting = new ManualResetEventSlim();
        using var mayDelete = new ManualResetEventSlim();
        _processes.DeleteFolder = folder =>
        {
            deleting.Set();
            mayDelete.Wait(TimeSpan.FromSeconds(30));
            Directory.Delete(folder, recursive: true);
        };
        try
        {
            var stop = Task.CompletedTask;
            if (crash)
                _launcher.Served[0].Crash();
            else
                stop = _processes.StopAsync("a", Ct);
            await Until(() => deleting.IsSet);

            var call = Acquire(module, Ct);
            await Task.Delay(300, Ct);
            Assert.False(call.IsCompleted);
            Assert.Single(_launcher.Served);

            mayDelete.Set();
            await stop;
            (await call).Dispose();
            Assert.Equal(2, _launcher.Served.Count);
        }
        finally
        {
            mayDelete.Set();
        }
    }

    private HeavyTurn Turn(long? megabytes) => new(_processes, new HostMemory(megabytes * 1024 * 1024), _clock);

    private Task<ModuleLease> Acquire(InstalledModule module, CancellationToken ct) => _processes.AcquireAsync(_catalog, module, ct);

    private InstalledModule Module(string id = "a", int? dataVersion = null)
    {
        var data = dataVersion is { } version ? $",\"dataVersion\":{version}" : "";
        var manifest = ModuleManifest.Parse(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"contract":"1.0","id":"{{id}}","name":"{{id}}","description":"Test","version":"1.0.0","run":"x.dll"{{data}}}"""));
        return new InstalledModule(
            id, Path.Combine(_folder, "m", id), Path.Combine(_folder, "t", id), manifest,
            new PackageState(new InstalledVersion("1.0.0", PackageSource.Image, TestPackages.Content), null, null, false, null), null);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10, Ct);
        Assert.True(condition());
    }

    private sealed class WarningLog : ILogger<ModuleProcesses>
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Lines.Enqueue(formatter(state, exception));
        }
    }
}
