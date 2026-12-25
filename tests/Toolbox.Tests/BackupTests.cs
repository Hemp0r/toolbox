using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Toolbox.Abstractions;
using Toolbox.Host.Data;
using Toolbox.Host.Maintenance;

namespace Toolbox.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly TestToolbox _toolbox = new();

    public void Dispose() => _toolbox.Dispose();

    [Fact]
    public async Task Backup_keeps_7_per_prefix_and_leaves_no_tmp_file()
    {
        var provider = await _toolbox.StartAndMigrate();
        var backups = provider.GetRequiredService<Backups>();
        var ct = TestContext.Current.CancellationToken;
        await backups.CreateAsync("daily", ct);

        string last = "";
        for (var i = 0; i < 9; i++)
        {
            _toolbox.Clock.Advance(TimeSpan.FromSeconds(1));
            last = await backups.CreateAsync("pre-migration", ct);
        }

        Assert.Equal(Path.Combine(_toolbox.DataDirectory, "backups", "pre-migration-20261223-120009.db"), last);
        Assert.Equal(
            ["daily-20261223-120000.db", .. Enumerable.Range(3, 7).Select(s => $"pre-migration-20261223-12000{s}.db")],
            _toolbox.BackupNames());
    }

    [Fact]
    public async Task Daily_backup_runs_once_per_24h_and_keeps_7()
    {
        var provider = await _toolbox.StartAndMigrate();
        var cleanup = CleanupServiceOf(provider);
        var created = new HashSet<string>();

        for (var hour = 0; hour < 10 * 24; hour++)
        {
            await cleanup.RunOnceAsync(TestContext.Current.CancellationToken);
            created.UnionWith(_toolbox.BackupNames("daily-*"));
            _toolbox.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.Equal(10, created.Count);
        Assert.Equal(
            Enumerable.Range(0, 7).Select(i => $"daily-{new DateTime(2026, 12, 26).AddDays(i):yyyyMMdd}-120000.db"),
            _toolbox.BackupNames());
    }

    [Fact]
    public async Task Failed_backup_leaves_no_tmp_file_and_keeps_the_error()
    {
        var provider = await _toolbox.StartAndMigrate();
        await using (var connection = new SqliteConnection($"Data Source={_toolbox.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE filler (x BLOB); "
                + "INSERT INTO filler SELECT randomblob(3000) FROM (WITH RECURSIVE n(i) AS "
                + "(SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200) SELECT i FROM n); "
                + "PRAGMA wal_checkpoint(TRUNCATE)";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        // Nur der eigene Pool: das Schließen sperrt die Datei kurz, und daran scheitert ein Test, der gerade startet.
        using (var pooled = new SqliteConnection($"Data Source={_toolbox.DatabaseFile}"))
            SqliteConnection.ClearPool(pooled);
        // Eine zerstörte Seite am Ende: VACUUM INTO bricht erst ab, wenn die Zieldatei schon da ist.
        await using (var file = File.Open(_toolbox.DatabaseFile, FileMode.Open))
        {
            file.Position = file.Length - 4096;
            file.Write(Enumerable.Repeat((byte)0xAB, 4096).ToArray());
        }

        await Assert.ThrowsAsync<SqliteException>(() => provider.GetRequiredService<Backups>()
            .CreateAsync("daily", TestContext.Current.CancellationToken));

        Assert.Empty(_toolbox.BackupNames());
    }

    [Fact]
    public async Task Backup_removes_old_tmp_files()
    {
        var provider = await _toolbox.StartAndMigrate();
        var folder = Directory.CreateDirectory(Path.Combine(_toolbox.DataDirectory, "backups")).FullName;
        File.WriteAllText(Path.Combine(folder, "daily-20261201-000000.db.tmp"), "Rest");
        File.WriteAllText(Path.Combine(folder, "pre-migration-20261201-000000.db.tmp"), "Rest");

        await provider.GetRequiredService<Backups>().CreateAsync("daily", TestContext.Current.CancellationToken);

        Assert.Equal(["daily-20261223-120000.db"], _toolbox.BackupNames());
    }

    [Fact]
    public async Task Cleanup_skips_disabled_modules()
    {
        var ct = TestContext.Current.CancellationToken;
        var ran = new List<string>();
        var provider = _toolbox.Start(["good"], services => services.AddSingleton(ran));
        await TestToolbox.Migrate(provider);
        var cleanup = CleanupServiceOf(provider);
        await cleanup.RunOnceAsync(ct);
        Assert.Equal(["good"], ran);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            db.Modules.Add(new ModuleSetting { ModuleId = "good", Disabled = true });
            await db.SaveChangesAsync(ct);
        }
        await cleanup.RunOnceAsync(ct);

        Assert.Equal(["good"], ran);
    }

    [Fact]
    public async Task Hanging_cleanup_task_times_out_and_is_not_started_twice()
    {
        var recorded = new List<Guid>();
        var hanging = new Hanging();
        var logs = new ErrorLog();
        var provider = _toolbox.Start(configure: services =>
        {
            services.AddLogging(logging => logging.AddProvider(logs));
            // Ohne das Backup davor beginnt das Zeitlimit, bevor RunOnceAsync zurückkehrt und die Uhr vorgeht.
            services.RemoveAll<ICleanupTask>();
            services.AddSingleton(hanging);
            services.AddScoped<ScopeMarker>();
            services.AddScoped<ICleanupTask, HangingTask>();
            services.AddScoped<ICleanupTask>(sp => new RecordingTask(sp.GetRequiredService<ScopeMarker>(), recorded));
        });
        await TestToolbox.Migrate(provider);
        var cleanup = CleanupServiceOf(provider);
        var ct = TestContext.Current.CancellationToken;

        var first = cleanup.RunOnceAsync(ct);
        await hanging.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        _toolbox.Clock.Advance(TimeSpan.FromMinutes(9));
        await Task.Delay(100, ct);
        Assert.False(first.IsCompleted);
        _toolbox.Clock.Advance(TimeSpan.FromMinutes(1));
        await first.WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Contains(logs.Messages, m => m.Contains(nameof(HangingTask)) && m.Contains("10 Minuten"));
        Assert.True(hanging.Token.IsCancellationRequested);
        Assert.Single(recorded);

        await cleanup.RunOnceAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Equal(1, hanging.Starts);
        Assert.False(hanging.Disposed.Task.IsCompleted);
        Assert.Equal(2, recorded.Count);

        hanging.Release.SetResult();
        await hanging.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    [Fact]
    public async Task Failing_cleanup_task_does_not_stop_others()
    {
        var recorded = new List<Guid>();
        var provider = _toolbox.Start(configure: services =>
        {
            services.AddScoped<ScopeMarker>();
            services.AddScoped<ICleanupTask>(sp => new FailingTask(sp.GetRequiredService<ScopeMarker>(), recorded));
            services.AddScoped<ICleanupTask>(sp => new RecordingTask(sp.GetRequiredService<ScopeMarker>(), recorded));
        });
        await TestToolbox.Migrate(provider);

        await CleanupServiceOf(provider).RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, recorded.Count);
        Assert.NotEqual(recorded[0], recorded[1]);
    }

    [Fact]
    public async Task Unconstructible_cleanup_task_does_not_stop_others()
    {
        var recorded = new List<Guid>();
        var provider = _toolbox.Start(configure: services =>
        {
            services.AddScoped<ScopeMarker>();
            services.AddScoped<ICleanupTask>(_ => throw new InvalidOperationException("Testfehler im Konstruktor"));
            services.AddScoped<ICleanupTask, TaskWithMissingDependency>();
            services.AddScoped<ICleanupTask>(sp => new RecordingTask(sp.GetRequiredService<ScopeMarker>(), recorded));
        });
        await TestToolbox.Migrate(provider);

        await CleanupServiceOf(provider).RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Single(recorded);
        Assert.Single(_toolbox.BackupNames("daily-*"));
    }

    [Fact]
    public async Task Cleanup_tasks_of_failed_modules_are_skipped()
    {
        var ran = new List<string>();
        var provider = _toolbox.Start(["badmigration", "good"], services => services.AddSingleton(ran));
        await TestToolbox.Migrate(provider);

        await CleanupServiceOf(provider).RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["good"], ran);
    }

    [Fact]
    public async Task Cleanup_disposes_scoped_tasks_after_each_run_and_keeps_singletons()
    {
        var log = new List<string>();
        var provider = _toolbox.Start(configure: services =>
        {
            services.AddSingleton(log);
            services.AddScoped<ICleanupTask, ScopedDisposableTask>();
            services.AddSingleton<ICleanupTask, SingletonDisposableTask>();
        });
        await TestToolbox.Migrate(provider);
        var cleanup = CleanupServiceOf(provider);

        await cleanup.RunOnceAsync(TestContext.Current.CancellationToken);
        await cleanup.RunOnceAsync(TestContext.Current.CancellationToken);
        await provider.DisposeAsync();

        Assert.Equal(2, log.Count(e => e == "scoped disposed"));
        Assert.Equal(1, log.Count(e => e == "singleton created"));
        Assert.Equal(1, log.Count(e => e == "singleton disposed"));
    }

    [Fact]
    public async Task Cleanup_runs_at_start_and_then_hourly()
    {
        var runs = new SemaphoreSlim(0);
        var provider = _toolbox.Start(configure: services =>
            services.AddSingleton<ICleanupTask>(new SignalingTask(runs)));
        await TestToolbox.Migrate(provider);
        var cleanup = CleanupServiceOf(provider);
        var ct = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(10);

        await cleanup.StartAsync(ct);
        Assert.True(await runs.WaitAsync(timeout, ct));
        Assert.False(await runs.WaitAsync(TimeSpan.FromMilliseconds(100), ct));

        _toolbox.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True(await runs.WaitAsync(timeout, ct));

        await cleanup.StopAsync(ct);
    }

    [Fact]
    public async Task Cleanup_leaves_services_returned_by_a_factory_to_the_container()
    {
        var log = new List<string>();
        var provider = _toolbox.Start(configure: services =>
        {
            services.AddSingleton(log);
            services.AddSingleton<SingletonDisposableTask>();
            services.AddScoped<ICleanupTask>(sp => sp.GetRequiredService<SingletonDisposableTask>());
        });
        await TestToolbox.Migrate(provider);

        await CleanupServiceOf(provider).RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("singleton disposed", log);
    }

    private static CleanupService CleanupServiceOf(IServiceProvider provider)
        => provider.GetServices<IHostedService>().OfType<CleanupService>().Single();

    private sealed class Hanging
    {
        public TaskCompletionSource Started { get; } = new();
        public TaskCompletionSource Release { get; } = new();
        public TaskCompletionSource Disposed { get; } = new();
        public CancellationToken Token { get; set; }
        public int Starts { get; set; }
    }

    /// <summary>Beachtet den Abbruch nicht.</summary>
    private sealed class HangingTask(Hanging state) : ICleanupTask, IDisposable
    {
        public Task RunAsync(CancellationToken ct)
        {
            state.Starts++;
            state.Token = ct;
            state.Started.TrySetResult();
            return state.Release.Task;
        }

        public void Dispose() => state.Disposed.TrySetResult();
    }

    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }

    private sealed class ScopeMarker
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class FailingTask(ScopeMarker scope, List<Guid> recorded) : ICleanupTask
    {
        public Task RunAsync(CancellationToken ct)
        {
            recorded.Add(scope.Id);
            throw new InvalidOperationException("Testfehler beim Aufräumen");
        }
    }

    private sealed class RecordingTask(ScopeMarker scope, List<Guid> recorded) : ICleanupTask
    {
        public Task RunAsync(CancellationToken ct)
        {
            recorded.Add(scope.Id);
            return Task.CompletedTask;
        }
    }

    private interface INotRegistered;

    private sealed class TaskWithMissingDependency(INotRegistered missing) : ICleanupTask
    {
        public Task RunAsync(CancellationToken ct) => Task.FromResult(missing);
    }

    private sealed class ScopedDisposableTask(List<string> log) : ICleanupTask, IDisposable
    {
        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() => log.Add("scoped disposed");
    }

    private sealed class SingletonDisposableTask : ICleanupTask, IDisposable
    {
        private readonly List<string> _log;

        public SingletonDisposableTask(List<string> log)
        {
            _log = log;
            log.Add("singleton created");
        }

        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() => _log.Add("singleton disposed");
    }

    private sealed class SignalingTask(SemaphoreSlim runs) : ICleanupTask
    {
        public Task RunAsync(CancellationToken ct)
        {
            runs.Release();
            return Task.CompletedTask;
        }
    }
}
