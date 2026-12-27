using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

public sealed class ModuleBackupTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeLauncher _launcher = new();
    private readonly ModuleCatalog _catalog = ModuleCatalog.Load([], [], [], NullLogger.Instance);
    private readonly ModuleBackups _backups;
    private readonly ModuleProcesses _processes;
    private readonly DailyModuleBackup _daily;
    private readonly InstalledModule _module;

    public ModuleBackupTests()
    {
        _backups = new ModuleBackups(Path.Combine(_folder, "b"), _clock);
        _processes = new ModuleProcesses(_catalog, _launcher, _backups, _clock, NullLogger<ModuleProcesses>.Instance);
        _daily = new DailyModuleBackup(_catalog, _processes, _backups, _clock, NullLogger<DailyModuleBackup>.Instance);
        _module = Module(dataVersion: 1);
        _catalog.Set(new ModuleEntry { Id = "a", Installed = _module });
        Directory.CreateDirectory(_module.DataFolder);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Database => Path.Combine(_module.DataFolder, "module.db");

    private string Backups => Path.Combine(_folder, "b", "a");

    private string[] BackupNames => Directory.Exists(Backups)
        ? [.. Directory.GetFiles(Backups).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)] : [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _launcher.Served)
            process.Kill();
        await _processes.StopAsync(CancellationToken.None);
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Backup_and_restore_bring_back_every_note()
    {
        Write("eins", "zwei");
        var name = await _backups.CreateAsync(_module, "daily", Ct);
        Assert.Equal("daily-20261226-120000.db", name);
        Write("drei");
        await File.WriteAllTextAsync(Database + "-journal", "rest", Ct);

        await _backups.RestoreAsync(_module, name!, Ct);
        Assert.Equal(["module.db"], Directory.GetFiles(_module.DataFolder).Select(Path.GetFileName));
        Assert.Equal(["eins", "zwei"], Notes(Database));
        Assert.Equal(["daily-20261226-120000.db"], BackupNames);
    }

    [Fact]
    public async Task Undo_frees_the_space_of_the_damaged_data_first()
    {
        Write("eins");
        var name = (await _backups.CreateAsync(_module, "pre-migration", Ct))!;
        await File.WriteAllTextAsync(Database, "halb", Ct);
        await File.WriteAllTextAsync(Database + "-journal", "halb", Ct);
        // Aus einer Pipe kommt die Sicherung erst, wenn der Test sie schreibt. So lässt sich dazwischen nachsehen.
        var backup = Path.Combine(Backups, name);
        var content = await File.ReadAllBytesAsync(backup, Ct);
        File.Delete(backup);
        using (var mkfifo = Process.Start("mkfifo", backup))
            await mkfifo.WaitForExitAsync(Ct);

        (_module.State! with { Pending = new PendingChange(_module.State.Current!, DataBefore.Backup, name) }).Write(_module.Folder);
        var undo = Task.Run(() => InstallRecovery.RunAsync(Path.Combine(_folder, "m"), Path.Combine(_folder, "b"), NullLogger.Instance), Ct);
        bool freed;
        await using (var pipe = await Task.Run(() => new FileStream(backup, FileMode.Open, FileAccess.Write), Ct))
        {
            for (var i = 0; i < 200 && Directory.GetFiles(_module.DataFolder).Length > 0; i++)
                await Task.Delay(10, Ct);
            freed = Directory.GetFiles(_module.DataFolder).Length == 0;
            await pipe.WriteAsync(content, Ct);
        }
        await undo;
        Assert.True(freed);
        Assert.Equal(["eins"], Notes(Database));
        Assert.Null(PackageState.Read(_module.Folder)!.Pending);
    }

    [Fact]
    public async Task Failed_restore_keeps_the_data_and_leaves_no_copy()
    {
        Write("eins");
        var name = (await _backups.CreateAsync(_module, "daily", Ct))!;
        await File.WriteAllTextAsync(Path.Combine(Backups, name) + "-wal", "x", Ct);
        TestFiles.SetMode(Path.Combine(Backups, name) + "-wal", TestFiles.Closed);
        Write("zwei");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _backups.RestoreAsync(_module, name, Ct));
        Assert.Equal(["eins", "zwei"], Notes(Database));
        Assert.Empty(Directory.GetFiles(_module.Folder, "*.tmp"));
    }

    [Fact]
    public async Task Backup_after_a_crash_is_complete()
    {
        // Eine offene Verbindung hinterlässt auf der Platte dasselbe wie ein hart beendetes Modul.
        await using var open = new SqliteConnection($"Data Source={Database};Pooling=False");
        await open.OpenAsync(Ct);
        Execute(open, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE notes(text); INSERT INTO notes VALUES('nur im wal')");
        Assert.NotEqual(0, new FileInfo(Database + "-wal").Length);

        var name = await _backups.CreateAsync(_module, "daily", Ct);
        Assert.Equal([name!, name + "-wal"], BackupNames);
        var other = Module(1, "b");
        Directory.CreateDirectory(other.DataFolder);
        Directory.Move(Backups, Path.Combine(_folder, "b", "b"));
        await _backups.RestoreAsync(other, name!, Ct);
        Assert.Equal(["nur im wal"], Notes(Path.Combine(other.DataFolder, "module.db")));
    }

    [Fact]
    public async Task Without_data_there_is_no_backup()
    {
        Assert.Null(await _backups.CreateAsync(_module, "daily", Ct));
        Directory.Delete(_module.DataFolder);
        Assert.Null(await _backups.CreateAsync(_module, "daily", Ct));
        Assert.False(_backups.IsDue(_module));
        Assert.Empty(BackupNames);
    }

    [Theory]
    [InlineData("module.db")]
    [InlineData("module.db-wal")]
    [InlineData("module.db-journal")]
    [InlineData("data")]
    public async Task Link_is_refused(string where)
    {
        Write("eins");
        var name = await _backups.CreateAsync(_module, "daily", Ct);
        _clock.Advance(TimeSpan.FromDays(2));
        var secret = Path.Combine(_folder, "geheim");
        if (where == "data")
        {
            Directory.CreateDirectory(secret);
            File.WriteAllText(Path.Combine(secret, "module.db"), "geheim");
            Directory.Delete(_module.DataFolder, recursive: true);
            Directory.CreateSymbolicLink(_module.DataFolder, secret);
            secret = Path.Combine(secret, "module.db");
        }
        else
        {
            File.WriteAllText(secret, "geheim");
            File.Delete(Path.Combine(_module.DataFolder, where));
            File.CreateSymbolicLink(Path.Combine(_module.DataFolder, where), secret);
        }

        await Assert.ThrowsAsync<ModuleStartException>(() => _backups.CreateAsync(_module, "daily", Ct));
        Assert.Equal([name!], BackupNames);

        if (where == "data")
            await Assert.ThrowsAsync<ModuleStartException>(() => _backups.RestoreAsync(_module, name!, Ct));
        else
        {
            // Zurückspielen ersetzt die Verknüpfung, nicht ihr Ziel.
            await _backups.RestoreAsync(_module, name!, Ct);
            Assert.Null(new FileInfo(Database).LinkTarget);
            Assert.Equal(["eins"], Notes(Database));
        }
        Assert.Equal("geheim", File.ReadAllText(secret));
    }

    [Theory]
    [InlineData("module.db")]
    [InlineData("module.db-wal")]
    public async Task Pipe_does_not_block(string where)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Gibt es dort nicht.");
        Write("eins");
        File.Delete(Path.Combine(_module.DataFolder, where));
        using (var mkfifo = Process.Start("mkfifo", Path.Combine(_module.DataFolder, where)))
            await mkfifo.WaitForExitAsync(Ct);
        var name = await _backups.CreateAsync(_module, "daily", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(where == "module.db" ? null : "daily-20261226-120000.db", name);
        Assert.DoesNotContain(BackupNames, file => file.EndsWith("-wal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_copy_leaves_no_backup()
    {
        Write("eins");
        // Ein Ordner am Platz der Begleitdatei: Das Kopieren scheitert, nachdem es begonnen hat.
        Write("zwei");
        await File.WriteAllTextAsync(Database + "-journal", "x", Ct);
        Directory.CreateDirectory(Path.Combine(Backups, "daily-20261226-120000.db-journal.tmp", "x"));
        await Assert.ThrowsAnyAsync<Exception>(() => _backups.CreateAsync(_module, "daily", Ct));
        Assert.Empty(BackupNames);
        Assert.True(_backups.IsDue(_module));

        // Nach dem Aufräumen geht es weiter.
        Directory.Delete(Path.Combine(Backups, "daily-20261226-120000.db-journal.tmp"), recursive: true);
        Assert.NotNull(await _backups.CreateAsync(_module, "daily", Ct));
    }

    [Fact]
    public async Task Keeps_seven_of_each()
    {
        for (var i = 0; i < 9; i++)
        {
            Write($"{i}");
            await File.WriteAllTextAsync(Database + "-journal", "x", Ct);
            await _backups.CreateAsync(_module, "daily", Ct);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
        await _backups.CreateAsync(_module, "pre-migration", Ct);
        Assert.Equal(7, BackupNames.Count(name => name.StartsWith("daily") && name.EndsWith(".db")));
        Assert.Equal(7, BackupNames.Count(name => name.StartsWith("daily") && name.EndsWith(".db-journal")));
        Assert.Single(BackupNames, name => name.StartsWith("pre-migration") && name.EndsWith(".db"));
        _backups.DeleteAll("a");
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task Same_state_is_not_saved_twice_before_a_migration()
    {
        Write("eins");
        var first = await _backups.CreateAsync(_module, "pre-migration", Ct);
        _clock.Advance(TimeSpan.FromMinutes(1));
        // Eine Migration, die jede Minute scheitert, verdrängte sonst die älteren Sicherungen.
        await _backups.RestoreAsync(_module, first!, Ct);
        Assert.Equal(first, await _backups.CreateAsync(_module, "pre-migration", Ct));
        Assert.Single(BackupNames);
    }

    [Fact]
    public async Task Daily_backup_does_not_wake_the_module()
    {
        Write("eins");
        await _daily.RunAsync(Ct);
        Assert.Single(BackupNames);
        Write("zwei");
        _clock.Advance(TimeSpan.FromHours(23));
        await _daily.RunAsync(Ct);
        Assert.Single(BackupNames);
        _clock.Advance(TimeSpan.FromHours(1));
        await _daily.RunAsync(Ct);
        Assert.Equal(2, BackupNames.Length);
        Assert.Empty(_launcher.Served);
    }

    [Fact]
    public async Task Nothing_changed_nothing_saved()
    {
        Write("eins");
        await _daily.RunAsync(Ct);
        _clock.Advance(TimeSpan.FromDays(3));
        await _daily.RunAsync(Ct);
        Assert.Single(BackupNames);
    }

    [Fact]
    public async Task Busy_module_is_paused_after_25_hours()
    {
        FakeProcess.WriteVersion(_module.DataFolder, 1);
        await _daily.RunAsync(Ct);
        var lease = await _processes.AcquireAsync("a", Ct);
        Write("eins");
        _clock.Advance(TimeSpan.FromHours(24));
        await _daily.RunAsync(Ct);
        Assert.Single(BackupNames);
        Assert.False(_launcher.Served[0].StopRequested);

        _clock.Advance(TimeSpan.FromHours(1));
        var round = _daily.RunAsync(Ct);
        await Task.Delay(100, Ct);
        var waiting = _processes.AcquireAsync("a", Ct);
        Assert.False(waiting.IsCompleted);
        lease.Dispose();
        await round.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Dispose();
        Assert.Equal(2, BackupNames.Count(name => name.EndsWith(".db")));
        Assert.Equal(2, _launcher.Served.Count);
    }

    [Fact]
    public async Task Older_database_is_backed_up_and_migrated()
    {
        FakeProcess.WriteVersion(_module.DataFolder, 1);
        _catalog.Set(new ModuleEntry { Id = "a", Installed = Module(dataVersion: 2) });
        (await _processes.AcquireAsync("a", Ct)).Dispose();
        Assert.Equal(2, ModuleData.ReadVersion(_module));
        Assert.StartsWith("pre-migration-", Assert.Single(BackupNames));
    }

    [Fact]
    public async Task Failed_migration_brings_the_older_database_back()
    {
        FakeProcess.WriteVersion(_module.DataFolder, 1);
        Write("eins");
        _catalog.Set(new ModuleEntry { Id = "a", Installed = Module(dataVersion: 2) });
        _launcher.MigrateExitCode = 3;
        _launcher.BeforeMigrateEnds = module => Execute(module.DataFolder, "DELETE FROM notes");
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<RejectedException>(() => _processes.AcquireAsync("a", Ct));
            Assert.Contains("Code 3", _processes.ErrorOf("a")?.ToString());
            Assert.Equal(1, ModuleData.ReadVersion(_module));
            Assert.Equal(["eins"], Notes(Database));
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Single(BackupNames);
    }

    private void Write(params string[] notes)
        => Execute(_module.DataFolder, "CREATE TABLE IF NOT EXISTS notes(text);"
            + string.Concat(notes.Select(note => $"INSERT INTO notes VALUES('{note}');")));

    private static void Execute(string folder, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(folder, "module.db")};Pooling=False");
        connection.Open();
        Execute(connection, sql);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Notes(string database)
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM notes";
        using var reader = command.ExecuteReader();
        var notes = new List<string>();
        while (reader.Read())
            notes.Add(reader.GetString(0));
        return notes;
    }

    private InstalledModule Module(int dataVersion, string id = "a")
    {
        var manifest = ModuleManifest.Parse(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"contract":"1.0","id":"{{id}}","name":"{{id}}","description":"Test","version":"1.0.0","run":"x.dll","dataVersion":{{dataVersion}}}"""));
        return new InstalledModule(id, Path.Combine(_folder, "m", id), Path.Combine(_folder, "t", id), manifest,
            new PackageState(new InstalledVersion("1.0.0", PackageSource.Image, TestPackages.Content), null, null, false, null), null);
    }
}
