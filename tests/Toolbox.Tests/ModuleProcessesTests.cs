using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

public sealed class ModuleProcessesTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeLauncher _launcher = new();
    private readonly ModuleProcesses _processes;

    public ModuleProcessesTests()
        => _processes = new ModuleProcesses(_launcher, _clock, NullLogger<ModuleProcesses>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _launcher.Served)
            process.Kill();
        await _processes.StopAsync(CancellationToken.None);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Concurrent_calls_share_one_start()
    {
        var module = Module();
        var leases = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => _processes.AcquireAsync(module, Ct)));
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
        var leaving = _processes.AcquireAsync(Module(), first.Token);
        var staying = _processes.AcquireAsync(Module(), Ct);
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
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        _clock.Advance(TimeSpan.FromMinutes(5));
        // Ein weiterer Aufruf fängt die Zeit von vorn an.
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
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
        using (await _processes.AcquireAsync(Module(), Ct))
        {
            (await _processes.AcquireAsync(Module(), Ct)).Dispose();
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
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        _clock.Advance(TimeSpan.FromMinutes(10));
        await Until(() => _launcher.Served[0].StopRequested);

        var call = _processes.AcquireAsync(Module(), Ct);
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
            Assert.Equal(503, (await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct))).Status);
        }
        Assert.Equal(ModuleState.Broken, _processes.StateOf("a"));
        Assert.Contains("Code 1", _processes.ErrorOf("a"));

        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        Assert.Equal(3, _launcher.Served.Count);

        // Nach einer Minute genau ein Versuch, dann wieder eine Minute Ruhe.
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        Assert.Equal(4, _launcher.Served.Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
        Assert.Null(_processes.ErrorOf("a"));
    }

    [Fact]
    public async Task Good_start_resets_the_count()
    {
        _launcher.Behaviors =
            [Behavior.ExitsAtOnce, Behavior.ExitsAtOnce, Behavior.Ready, Behavior.ExitsAtOnce, Behavior.ExitsAtOnce];
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        Assert.NotEqual(ModuleState.Broken, _processes.StateOf("a"));
    }

    [Fact]
    public async Task Crash_after_a_good_start_is_no_failed_start()
    {
        for (var i = 0; i < 5; i++)
        {
            (await _processes.AcquireAsync(Module(), Ct)).Dispose();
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
        var call = _processes.AcquireAsync(Module(), Ct);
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
        Assert.NotNull(_processes.ErrorOf("a"));
    }

    [Fact]
    public async Task Every_start_has_a_new_secret_and_an_empty_temp_folder()
    {
        var module = Module();
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "fremd")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "wichtig"), "", Ct);
        (await _processes.AcquireAsync(module, Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        Directory.CreateSymbolicLink(Path.Combine(module.TempFolder, "link"), outside);

        (await _processes.AcquireAsync(module, Ct)).Dispose();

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
        (await _processes.AcquireAsync(module, Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        (await _processes.AcquireAsync(module, Ct)).Dispose();

        Assert.Single(_launcher.Migrated);
        Assert.Equal(2, _launcher.Served.Count);
    }

    [Fact]
    public async Task Failed_migration_is_a_failed_start()
    {
        _launcher.MigrateExitCode = 1;
        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(dataVersion: 1), Ct));
        Assert.Empty(_launcher.Served);
        Assert.Contains("Code 1", _processes.ErrorOf("a"));
    }

    [Fact]
    public async Task Other_data_version_does_not_start()
    {
        var module = Module(dataVersion: 2);
        Directory.CreateDirectory(module.DataFolder);
        FakeProcess.WriteVersion(module.DataFolder, 3);

        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(module, Ct));

        Assert.Equal("Die Daten sind auf Stand 3, das Modul erwartet 2.", _processes.ErrorOf("a"));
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

        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(module, Ct));

        Assert.Contains("module.db", _processes.ErrorOf("a"));
        Assert.Empty(_launcher.Served);
    }

    [Fact]
    public async Task Broken_database_does_not_start()
    {
        var module = Module(dataVersion: 1);
        Directory.CreateDirectory(module.DataFolder);
        await File.WriteAllTextAsync(Path.Combine(module.DataFolder, "module.db"), new string('x', 200), Ct);

        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(module, Ct));

        Assert.Contains("module.db", _processes.ErrorOf("a"));
    }

    [Fact]
    public async Task Waiting_ends_after_thirty_seconds_but_the_start_goes_on()
    {
        var gate = new TaskCompletionSource();
        _launcher.MigrateGate = gate.Task;
        var module = Module(dataVersion: 1);
        var call = _processes.AcquireAsync(module, Ct);
        await Until(() => _launcher.Migrated.Count == 1);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(100, Ct);
        Assert.False(call.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(503, (await Assert.ThrowsAsync<RejectedException>(() => call)).Status);
        Assert.Equal(ModuleState.Starting, _processes.StateOf("a"));

        gate.SetResult();
        (await _processes.AcquireAsync(module, Ct)).Dispose();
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

        (await _processes.AcquireAsync(module, Ct)).Dispose();

        Assert.Single(_launcher.Migrated);
    }

    [Fact]
    public async Task Error_while_stopping_does_not_block_the_next_start()
    {
        _launcher.StopThrows = true;
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        await _launcher.Served[0].Exited;

        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        Assert.Equal(2, _launcher.Served.Count);
        _launcher.StopThrows = false;
    }

    [Fact]
    public async Task Shutdown_stops_all_at_once()
    {
        _launcher.Behaviors = [Behavior.HangsOnStop];
        foreach (var id in (string[])["a", "b", "c"])
            (await _processes.AcquireAsync(Module(id), Ct)).Dispose();

        var stop = _processes.StopAsync(Ct);
        await Until(() => _launcher.Served.All(p => p.StopRequested));
        _clock.Advance(TimeSpan.FromSeconds(10));
        await stop;

        Assert.All(_launcher.Served, p => Assert.True(p.Killed));
        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        Assert.Equal(3, _launcher.Served.Count);
    }

    [Fact]
    public async Task Shutdown_during_a_start_leaves_no_process()
    {
        _launcher.Behaviors = [Behavior.NeverReady];
        var call = _processes.AcquireAsync(Module(), Ct);
        await Until(() => _launcher.Served.Count == 1);

        await _processes.StopAsync(Ct);

        await Assert.ThrowsAsync<RejectedException>(() => call);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);
    }

    [Fact]
    public async Task Long_answer_does_not_reach_the_log()
    {
        _launcher.Behaviors = [Behavior.LongVersion];
        await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync(Module(), Ct));
        var error = _processes.ErrorOf("a")!;
        Assert.Contains("999", error);
        Assert.InRange(error.Length, 0, 300);
    }

    [Fact]
    public async Task Module_goes_back_to_sleep_when_nobody_else_used_it()
    {
        var lease = await _processes.AcquireAsync(Module(), Ct);
        await _processes.SleepAgainAsync(lease);
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));

        lease = await _processes.AcquireAsync(Module(), Ct);
        (await _processes.AcquireAsync(Module(), Ct)).Dispose();
        await _processes.SleepAgainAsync(lease);
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
    }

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
}
