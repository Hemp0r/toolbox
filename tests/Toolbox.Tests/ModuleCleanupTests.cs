using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

public sealed class ModuleCleanupTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    // Nur für die Liste der abgeschalteten Module.
    private readonly ToolboxFactory _factory = new();
    private readonly InProcessLauncher _launcher;
    private readonly ModuleBackups _backups;
    private readonly ModuleProcesses _processes;
    private readonly ModuleCatalog _catalog = ModuleCatalog.Load([], [], [], NullLogger.Instance);

    public ModuleCleanupTests()
    {
        _launcher = new InProcessLauncher(module => new ProbeModule(module.Id), _clock);
        _backups = new ModuleBackups(Path.Combine(_folder, "b"), _clock);
        _processes = new ModuleProcesses(_catalog, _launcher, _backups, _clock, NullLogger<ModuleProcesses>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _processes.StopAsync(CancellationToken.None);
        _factory.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Runs_at_start_and_then_every_cleanupHours()
    {
        var cleanup = Create("a");
        for (var hour = 0; hour <= 24; hour++)
        {
            await cleanup.RunOnceAsync(Ct);
            Assert.Equal(hour < 24 ? 1 : 2, _launcher.Starts);
            _clock.Advance(TimeSpan.FromHours(1));
        }
        Assert.Equal(2, Cleanups("a"));
    }

    [Fact]
    public async Task Small_delays_do_not_skip_a_turn()
    {
        var cleanup = Create("a");
        await cleanup.RunOnceAsync(Ct);
        _clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(30));
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(2, Cleanups("a"));
    }

    [Fact]
    public async Task Wakes_modules_one_by_one_and_lets_them_sleep()
    {
        await Create("a", "b", "c").RunOnceAsync(Ct);
        Assert.All((string[])["a", "b", "c"], id =>
        {
            Assert.Equal(1, Cleanups(id));
            Assert.Equal(ModuleState.Asleep, _processes.StateOf(id));
        });
        Assert.Equal(1, _launcher.MostAtOnce);
    }

    [Fact]
    public async Task Module_in_use_stays_awake()
    {
        var cleanup = Create("a");
        (await _processes.AcquireAsync("a", Ct)).Dispose();
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(1, Cleanups("a"));
        Assert.Equal(ModuleState.Running, _processes.StateOf("a"));
        Assert.Equal(1, _launcher.Starts);
    }

    [Fact]
    public async Task Runs_without_a_user()
    {
        await Create("a").RunOnceAsync(Ct);
        // Die Notiz nennt jede Kopfzeile des Kerns außer dem Geheimnis.
        Assert.Equal("aufgeräumt", Notes("a").Single());
    }

    [Fact]
    public async Task Disabled_module_is_not_cleaned()
    {
        var cleanup = Create("a");
        await _factory.SetModule("a", disabled: true);
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(0, _launcher.Starts);

        await _factory.SetModule("a");
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(1, Cleanups("a"));
    }

    [Fact]
    public async Task Module_is_cleaned_only_once_it_is_set_up()
    {
        var cleanup = Create("a");
        var entry = _catalog.Entries.Single();
        entry.Pending = true;
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(0, _launcher.Starts);

        entry.Pending = false;
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(1, Cleanups("a"));
    }

    [Fact]
    public async Task Failing_cleanup_does_not_stop_the_others()
    {
        var cleanup = Create("a", "b");
        FakeProcess.WriteVersion(Directory.CreateDirectory(Path.Combine(_folder, "m", "a", "data")).FullName, 9);
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(1, Cleanups("b"));
    }

    [Fact]
    public async Task Failed_cleanup_is_repeated_after_an_hour()
    {
        var cleanup = Create("a");
        var data = Directory.CreateDirectory(Path.Combine(_folder, "m", "a", "data")).FullName;
        FakeProcess.WriteVersion(data, 9);
        await cleanup.RunOnceAsync(Ct);

        File.Delete(Path.Combine(data, "module.db"));
        _clock.Advance(TimeSpan.FromHours(1));
        await cleanup.RunOnceAsync(Ct);
        Assert.Equal(1, Cleanups("a"));
    }

    [Fact]
    public async Task Ends_after_ten_minutes()
    {
        var cleanup = Create("a", "b");
        (await _processes.AcquireAsync("a", Ct)).Dispose();
        await _processes.StopAsync("a", Ct);
        await File.WriteAllTextAsync(Path.Combine(_folder, "m", "a", "data", "hang"), "", Ct);

        var run = cleanup.RunOnceAsync(Ct);
        for (var i = 0; i < 500 && _processes.StateOf("a") != ModuleState.Running; i++)
            await Task.Delay(10, Ct);
        await Task.Delay(200, Ct);
        _clock.Advance(TimeSpan.FromMinutes(9));
        await Task.Delay(100, Ct);
        Assert.False(run.IsCompleted);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(0, Cleanups("a"));
        Assert.Equal(1, Cleanups("b"));
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("a"));
    }

    private CleanupService Create(params string[] ids)
    {
        foreach (var id in ids)
            TestPackages.Install(Path.Combine(_folder, "m"), id);
        foreach (var module in Installed())
            _catalog.Set(new ModuleEntry { Id = module.Id, Installed = module });
        return new CleanupService(
            new CleanupTasks(new ServiceCollection()), _catalog,
            new ModuleCalls(_processes, _factory.Services.GetRequiredService<ModuleRoles>(), _clock, NullLogger<ModuleCalls>.Instance),
            new DailyModuleBackup(_catalog, _processes, _backups, _clock, NullLogger<DailyModuleBackup>.Instance),
            _factory.Services, _clock, NullLogger<CleanupService>.Instance);
    }

    private IReadOnlyList<InstalledModule> Installed()
        => InstalledModules.Load(
            new ModuleStorage(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), Protection.None, false), NullLogger.Instance);

    private int Cleanups(string id) => Notes(id).Count;

    private List<string> Notes(string id)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(_folder, "m", id, "data", "module.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Text FROM probe_notes";
        using var reader = command.ExecuteReader();
        var notes = new List<string>();
        while (reader.Read())
            notes.Add(reader.GetString(0));
        return notes;
    }
}
