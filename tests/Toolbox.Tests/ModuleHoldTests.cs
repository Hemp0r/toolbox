using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Ein Modul anhalten, daran arbeiten und wieder freigeben.</summary>
public sealed class ModuleHoldTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeLauncher _launcher = new();
    private readonly ModuleCatalog _catalog = ModuleCatalog.Load([], [], [], NullLogger.Instance);
    private readonly ModuleProcesses _processes;

    public ModuleHoldTests()
    {
        _processes = new ModuleProcesses(_catalog, _launcher, new ModuleBackups(Path.Combine(_folder, "b"), TimeProvider.System), _clock, NullLogger<ModuleProcesses>.Instance);
        Install("1.0.0");
    }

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
    public async Task New_requests_wait_until_the_hold_ends()
    {
        (await _processes.AcquireAsync("a", Ct)).Dispose();
        var hold = await _processes.HoldAsync("a", Ct);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);

        var calls = Enumerable.Range(0, 5).Select(_ => _processes.AcquireAsync("a", Ct)).ToList();
        await Task.Delay(100, Ct);
        Assert.All(calls, call => Assert.False(call.IsCompleted));
        Assert.Single(_launcher.Served);

        Install("1.1.0");
        await hold.DisposeAsync();
        foreach (var lease in await Task.WhenAll(calls))
            lease.Dispose();
        Assert.Equal(2, _launcher.Served.Count);
        Assert.Equal("1.1.0", _launcher.Served[^1].Launch.Module.Manifest!.Version.ToString());
    }

    [Fact]
    public async Task Running_requests_get_thirty_seconds()
    {
        var lease = await _processes.AcquireAsync("a", Ct);
        var holding = _processes.HoldAsync("a", Ct);
        await Task.Delay(100, Ct);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(50, Ct);
        Assert.False(_launcher.Served[0].StopRequested);
        Assert.False(lease.Ending.IsCancellationRequested);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await using var hold = await holding;
        Assert.True(lease.Ending.IsCancellationRequested);
        Assert.Equal(503, lease.Refusal!.Status);
        Assert.Equal("„a“ wird gerade aktualisiert. Versuch es gleich noch einmal.", lease.Refusal.Message);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);
        lease.Dispose();
    }

    [Fact]
    public async Task Hold_starts_as_soon_as_the_last_request_is_done()
    {
        var lease = await _processes.AcquireAsync("a", Ct);
        var holding = _processes.HoldAsync("a", Ct);
        await Task.Delay(50, Ct);
        Assert.False(holding.IsCompleted);
        lease.Dispose();
        await using var hold = await holding.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(lease.Ending.IsCancellationRequested);
    }

    [Fact]
    public async Task Waiting_longer_than_thirty_seconds_is_503()
    {
        await using var hold = await _processes.HoldAsync("a", Ct);
        var call = _processes.AcquireAsync("a", Ct);
        await Task.Delay(50, Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var error = await Assert.ThrowsAsync<RejectedException>(() => call);
        Assert.Equal((503, "„a“ wird gerade aktualisiert. Versuch es gleich noch einmal."), (error.Status, error.Message));
    }

    [Fact]
    public async Task Second_hold_waits_for_the_first()
    {
        var first = await _processes.HoldAsync("a", Ct);
        var second = _processes.HoldAsync("a", Ct);
        await using (await _processes.HoldAsync("b", Ct))
            await Task.Delay(50, Ct);
        Assert.False(second.IsCompleted);
        await first.DisposeAsync();
        await using var hold = await second.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Hold_ends_a_start_in_progress()
    {
        _launcher.Behaviors = [Behavior.NeverReady, Behavior.Ready];
        var call = _processes.AcquireAsync("a", Ct);
        await Until(() => _launcher.Served.Count == 1);

        var hold = await _processes.HoldAsync("a", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);
        Assert.False(call.IsCompleted);
        Assert.Null(_processes.ErrorOf("a"));

        await hold.DisposeAsync();
        (await call).Dispose();
    }

    [Fact]
    public async Task Disabled_module_is_not_woken_by_waiting_callers()
    {
        _launcher.Behaviors = [Behavior.NeverReady, Behavior.Ready];
        var calls = Enumerable.Range(0, 10).Select(_ => _processes.AcquireAsync("a", Ct)).ToList();
        await Until(() => _launcher.Served.Count == 1);

        _processes.SetEnabled("a", false);
        foreach (var call in calls)
            Assert.Equal(404, (await Assert.ThrowsAsync<RejectedException>(() => call)).Status);
        Assert.Single(_launcher.Served);
        Assert.True(_launcher.Served[0].Exited.IsCompleted);

        _processes.SetEnabled("a", true);
        (await _processes.AcquireAsync("a", Ct)).Dispose();
    }

    [Fact]
    public async Task Disabling_ends_running_requests()
    {
        using var lease = await _processes.AcquireAsync("a", Ct);
        _processes.SetEnabled("a", false);
        await Until(() => _launcher.Served[0].Exited.IsCompleted);
        Assert.Equal(404, lease.Refusal!.Status);
    }

    [Fact]
    public async Task Removed_module_is_404_for_those_who_waited()
    {
        var hold = await _processes.HoldAsync("a", Ct);
        var call = _processes.AcquireAsync("a", Ct);
        _catalog.Remove("a");
        await hold.DisposeAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<RejectedException>(() => call)).Status);
        Assert.Empty(_launcher.Served);
    }

    [Fact]
    public async Task New_version_is_prepared_and_tried_during_the_hold()
    {
        Install("1.0.0", dataVersion: 1);
        (await _processes.AcquireAsync("a", Ct)).Dispose();
        await using var hold = await _processes.HoldAsync("a", Ct);
        var next = Module("1.1.0", dataVersion: 2);

        await hold.PrepareDataAsync(next, Ct);
        Assert.Equal(2, ModuleData.ReadVersion(next));
        // Ein zweites Mal ist nichts zu tun.
        await hold.PrepareDataAsync(next, Ct);
        Assert.Equal(2, _launcher.Migrated.Count);

        Assert.Equal("1.1.0", (await hold.TryAsync(next, Ct)).Info.Version);
        Assert.True(_launcher.Served[^1].Exited.IsCompleted);
    }

    [Fact]
    public async Task Failure_during_the_hold_is_named_and_leaves_no_process()
    {
        await using var hold = await _processes.HoldAsync("a", Ct);
        _launcher.Behaviors = [Behavior.WrongVersion];
        Assert.Contains("9.9.9",
            (await Assert.ThrowsAsync<ModuleStartException>(() => hold.TryAsync(Module("1.1.0"), Ct))).Message);
        _launcher.MigrateExitCode = 3;
        Assert.Contains("Code 3", (await Assert.ThrowsAsync<ModuleStartException>(
            () => hold.PrepareDataAsync(Module("1.1.0", dataVersion: 1), Ct))).Message);
        Assert.All(_launcher.Served, process => Assert.True(process.Exited.IsCompleted));
    }

    [Fact]
    public async Task Shutdown_during_a_hold_ends_everything()
    {
        await using var hold = await _processes.HoldAsync("a", Ct);
        _launcher.Behaviors = [Behavior.NeverReady];
        var trial = hold.TryAsync(Module("1.1.0"), Ct);
        var call = _processes.AcquireAsync("a", Ct);
        await Until(() => _launcher.Served.Count == 1);

        await _processes.StopAsync(CancellationToken.None);

        Assert.True(_launcher.Served[0].Exited.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => trial);
        await Assert.ThrowsAsync<RejectedException>(() => call.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    private void Install(string version, int? dataVersion = null)
        => _catalog.Set(new ModuleEntry { Id = "a", Installed = Module(version, dataVersion) });

    private InstalledModule Module(string version, int? dataVersion = null)
    {
        var data = dataVersion is { } expected ? $",\"dataVersion\":{expected}" : "";
        var manifest = ModuleManifest.Parse(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"contract":"1.0","id":"a","name":"a","description":"Test","version":"{{version}}","run":"x.dll"{{data}}}"""));
        return new InstalledModule("a", Path.Combine(_folder, "m", "a"), Path.Combine(_folder, "t", "a"), manifest,
            new PackageState(new InstalledVersion(version, PackageSource.Image, TestPackages.Content), null, null, false, null), null);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10, Ct);
        Assert.True(condition());
    }
}
