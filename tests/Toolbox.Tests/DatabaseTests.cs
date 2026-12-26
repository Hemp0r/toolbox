using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly TestToolbox _toolbox = new();

    public void Dispose() => _toolbox.Dispose();

    [Fact]
    public async Task Creates_core_and_module_tables()
    {
        await _toolbox.StartAndMigrate("good");

        var tables = await Tables();
        Assert.Contains("core_users", tables);
        Assert.Contains("core_tokens", tables);
        Assert.Contains("core___EFMigrationsHistory", tables);
        Assert.Contains("good_items", tables);
        Assert.Contains("good___EFMigrationsHistory", tables);
    }

    [Fact]
    public async Task Module_model_uses_prefixed_table_names()
    {
        var provider = await _toolbox.StartAndMigrate("good");

        using var scope = provider.CreateScope();
        var context = TestToolbox.ModuleContext(scope.ServiceProvider, "good");

        Assert.Equal(["good_items"], context.Model.GetEntityTypes().Select(t => t.GetTableName()));
    }

    [Fact]
    public async Task Unique_indexes_protect_users_and_tokens()
    {
        await _toolbox.StartAndMigrate();

        var indexes = await TestToolbox.Query(_toolbox.DatabaseFile,
            "SELECT sql FROM sqlite_master WHERE type = 'index' AND sql IS NOT NULL ORDER BY sql");

        Assert.Equal(2, indexes.Count);
        Assert.Contains(indexes, i => i.StartsWith("CREATE UNIQUE INDEX") && i.Contains("(\"Hash\")"));
        Assert.Contains(indexes, i => i.StartsWith("CREATE UNIQUE INDEX") && i.Contains("(\"Issuer\", \"Subject\")"));
    }

    [Fact]
    public async Task Uses_wal()
    {
        await _toolbox.StartAndMigrate();

        var mode = await TestToolbox.Query(_toolbox.DatabaseFile, "PRAGMA journal_mode");

        Assert.Equal(["wal"], mode);
    }

    [Fact]
    public async Task Datetimes_come_back_as_utc()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = await _toolbox.StartAndMigrate("good");
        var time = new DateTime(2026, 12, 23, 8, 30, 0, DateTimeKind.Utc);

        using (var scope = provider.CreateScope())
        {
            var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            core.Users.Add(new User { Issuer = "i", Subject = "s", Name = "n", CreatedAt = time });
            await core.SaveChangesAsync(ct);

            var module = TestToolbox.ModuleContext(scope.ServiceProvider, "good");
            var item = Activator.CreateInstance(module.Model.GetEntityTypes().Single().ClrType)!;
            module.Entry(item).Property("CreatedAt").CurrentValue = time;
            module.Entry(item).Property("DoneAt").CurrentValue = time;
            module.Add(item);
            await module.SaveChangesAsync(ct);
        }

        using (var scope = provider.CreateScope())
        {
            var user = await scope.ServiceProvider.GetRequiredService<CoreDbContext>().Users.SingleAsync(ct);
            AssertUtc(time, user.CreatedAt);

            var module = TestToolbox.ModuleContext(scope.ServiceProvider, "good");
            var item = module.Find(module.Model.GetEntityTypes().Single().ClrType,
                Guid.Parse((await TestToolbox.Query(_toolbox.DatabaseFile, "SELECT Id FROM good_items")).Single()))!;
            AssertUtc(time, (DateTime)module.Entry(item).Property("CreatedAt").CurrentValue!);
            AssertUtc(time, (DateTime)module.Entry(item).Property("DoneAt").CurrentValue!);
        }
    }

    [Fact]
    public async Task Failing_module_migration_disables_module()
    {
        await _toolbox.StartAndMigrate("badmigration", "good");

        var bad = _toolbox.Catalog.Entries.Single(e => e.Id == "badmigration");
        Assert.False(bad.IsActive);
        Assert.Contains("Migration", bad.Error);
        Assert.True(_toolbox.Catalog.Entries.Single(e => e.Id == "good").IsActive);
        var tables = await Tables();
        Assert.Contains("good_items", tables);
        Assert.DoesNotContain("badmigration_items", tables);
    }

    [Theory]
    [InlineData("unknownid", "nirgends")]
    [InlineData("foreignid", "good")]
    [InlineData("wrongprefix", "falsch")]
    public async Task Module_with_wrong_context_id_is_disabled_before_migrating(string module, string wrongId)
    {
        var provider = await _toolbox.StartAndMigrate(module, "good");

        var faulty = _toolbox.Catalog.Entries.Single(e => e.Id == module);
        Assert.False(faulty.IsActive);
        Assert.Contains($"\"{module}\"", faulty.Error);
        Assert.Contains($"\"{wrongId}\"", faulty.Error);

        Assert.True(_toolbox.Catalog.Entries.Single(e => e.Id == "good").IsActive);
        Assert.Equal(
            ["__EFMigrationsLock", "core___EFMigrationsHistory", "core_module_grants", "core_module_roles", "core_modules", "core_setup",
             "core_tokens", "core_users",
             "good___EFMigrationsHistory", "good_items"],
            (await Tables()).Order(StringComparer.Ordinal));
        using var scope = provider.CreateScope();
        Assert.Single(TestToolbox.ModuleContext(scope.ServiceProvider, "good").Model.GetEntityTypes());
    }

    [Fact]
    public async Task Failing_core_migration_aborts_start()
    {
        // Eine fremde Tabelle mit dem Namen einer Kern-Tabelle.
        Directory.CreateDirectory(_toolbox.DataDirectory);
        await TestToolbox.Query(_toolbox.DatabaseFile, "CREATE TABLE core_users (x TEXT)");
        var provider = _toolbox.Start(["good"]);

        var error = await Assert.ThrowsAsync<SqliteException>(() => TestToolbox.Migrate(provider));

        Assert.Contains("core_users", error.Message);
        Assert.DoesNotContain("good_items", await Tables());
    }

    [Fact]
    public async Task Pending_migration_on_existing_db_creates_backup()
    {
        var provider = await _toolbox.StartAndMigrate();
        using (var scope = provider.CreateScope())
        {
            var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            core.Users.Add(new User { Issuer = "i", Subject = "s", Name = "vorher" });
            await core.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await _toolbox.StartAndMigrate("good");

        var name = Assert.Single(_toolbox.BackupNames());
        Assert.Equal("pre-migration-20261223-120000.db", name);
        var backup = Path.Combine(_toolbox.DataDirectory, "backups", name);
        Assert.Equal(["vorher"], await TestToolbox.Query(backup, "SELECT Name FROM core_users"));
        Assert.DoesNotContain("good_items", await TestToolbox.Query(backup, "SELECT name FROM sqlite_master"));
    }

    [Fact]
    public async Task Snippets_from_before_the_size_column_survive_with_their_size()
    {
        var ct = TestContext.Current.CancellationToken;
        // Umlaut, Emoji, Nullzeichen, BOM: hier weichen Zeichen und Bytes voneinander ab.
        string[] contents = ["abc", "Grüße 👋\r\n", "vor\0nach", "\uFEFFx", new string('ü', 512 * 1024)];
        var provider = await _toolbox.StartAndMigrate("snippets");
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = TestToolbox.ModuleContext(scope.ServiceProvider, "snippets").Database;
            await db.MigrateAsync("20261223212638_Initial", ct);
            foreach (var content in contents)
                await db.ExecuteSqlAsync(
                    $"INSERT INTO snippets_snippets (Id, UserId, Content, CreatedAt) VALUES ({Guid.CreateVersion7()}, 'u', {content}, 't')", ct);
        }

        await _toolbox.StartAndMigrate("snippets");

        const string rows = "FROM snippets_snippets ORDER BY rowid";
        Assert.Equal(contents, await TestToolbox.Query(_toolbox.DatabaseFile, $"SELECT Content {rows}"));
        Assert.Equal(contents.Select(c => $"{Encoding.UTF8.GetByteCount(c)}"),
            await TestToolbox.Query(_toolbox.DatabaseFile, $"SELECT Size {rows}"));
        Assert.Single(_toolbox.BackupNames("pre-migration-*"));
    }

    [Fact]
    public async Task Existing_users_survive_the_migration()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = await _toolbox.StartAndMigrate();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>().Database;
            await db.MigrateAsync("20261224152839_AgentTokens", ct);
            foreach (var name in new[] { "anna", "bert" })
                await db.ExecuteSqlAsync(
                    $"INSERT INTO core_users (Id, Issuer, Subject, Name, Disabled, SessionStamp, CreatedAt) VALUES ({Guid.CreateVersion7()}, 'i', {name}, {name}, 0, {Guid.NewGuid()}, '2026-12-01 00:00:00')", ct);
        }

        provider = await _toolbox.StartAndMigrate();

        await using var after = provider.CreateAsyncScope();
        var users = await after.ServiceProvider.GetRequiredService<CoreDbContext>().Users.OrderBy(u => u.Name).ToListAsync(ct);
        Assert.Equal(["anna", "bert"], users.Select(u => u.Name));
        Assert.All(users, u => Assert.Equal((false, 0, null), (u.IsAdmin, u.Groups.Length, u.GroupsReadAt)));
        Assert.Single(_toolbox.BackupNames("pre-migration-*"));
    }

    /// <summary>Sonst läse jede Anfrage zum Anlegen alle Inhalte des Nutzers.</summary>
    [Theory]
    [InlineData("SELECT SUM(Size) FROM snippets_snippets WHERE UserId = 'u'")]
    [InlineData("SELECT COUNT(*) FROM snippets_snippets WHERE UserId = 'u'")]
    public async Task Snippet_usage_is_answered_by_an_index(string sql)
    {
        await _toolbox.StartAndMigrate("snippets");
        await using var connection = new SqliteConnection($"Data Source={_toolbox.DatabaseFile};Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {sql}";
        await using var plan = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        Assert.True(await plan.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Contains("USING COVERING INDEX", plan.GetString(3));
    }

    [Fact]
    public async Task Fresh_db_creates_no_backup()
    {
        await _toolbox.StartAndMigrate("good");

        Assert.Empty(_toolbox.BackupNames());
    }

    [Fact]
    public async Task Second_start_without_changes_creates_no_backup()
    {
        await _toolbox.StartAndMigrate("good");

        await _toolbox.StartAndMigrate("good");

        Assert.Empty(_toolbox.BackupNames());
    }

    [Fact]
    public async Task Stale_migration_lock_does_not_block_start()
    {
        await _toolbox.StartAndMigrate();
        // So sieht die Datei aus, wenn der Prozess mitten in einer Migration beendet wurde.
        await TestToolbox.Query(_toolbox.DatabaseFile,
            "CREATE TABLE IF NOT EXISTS __EFMigrationsLock (Id INTEGER PRIMARY KEY, Timestamp TEXT NOT NULL)");
        await TestToolbox.Query(_toolbox.DatabaseFile, "INSERT INTO __EFMigrationsLock VALUES (1, '2026-12-23')");
        var provider = _toolbox.Start(["good"]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        await provider.GetRequiredService<DatabaseMigrator>().MigrateAsync(timeout.Token);

        Assert.Contains("good_items", await Tables());
    }

    [Fact]
    public async Task Concurrent_migration_fails_with_clear_message()
    {
        var provider = _toolbox.Start();
        Directory.CreateDirectory(_toolbox.DataDirectory);
        var lockFile = Path.Combine(_toolbox.DataDirectory, "migration.lock");

        // Hält die Datei so, wie es ein zweiter Prozess während seiner Migration tut.
        using (new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestToolbox.Migrate(provider));

            Assert.Contains(lockFile, error.Message);
            Assert.Contains("anderer Prozess", error.Message);
            Assert.False(File.Exists(_toolbox.DatabaseFile));
        }

        // Die liegengebliebene Datei allein sperrt nichts.
        await TestToolbox.Migrate(provider);
        Assert.True(File.Exists(lockFile));
        Assert.Contains("core_users", await Tables());
    }

    [Fact]
    public async Task Repeated_failed_module_migration_keeps_first_backup()
    {
        await _toolbox.StartAndMigrate();

        for (var restart = 0; restart < 10; restart++)
        {
            await _toolbox.StartAndMigrate("badmigration");
            _toolbox.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(["pre-migration-20261223-120000.db"], _toolbox.BackupNames());
    }

    [Fact]
    public async Task Changed_pending_migrations_create_new_backup()
    {
        await _toolbox.StartAndMigrate();
        await StartAMinuteLater("badmigration");

        // Eine weitere ausstehende Migration.
        await StartAMinuteLater("badmigration", "good");
        Assert.Equal(2, _toolbox.BackupNames().Length);

        // Nichts steht mehr aus: die nächste Migration wird wieder gesichert, auch dieselbe wie zuvor.
        await StartAMinuteLater();
        await StartAMinuteLater("badmigration");
        Assert.Equal(3, _toolbox.BackupNames().Length);
    }

    [Fact]
    public async Task Successful_migration_forgets_the_backed_up_set()
    {
        await _toolbox.StartAndMigrate();

        await _toolbox.StartAndMigrate("good");

        Assert.False(File.Exists(Path.Combine(_toolbox.DataDirectory, "pre-migration.pending")));
    }

    [Fact]
    public async Task Failed_backup_is_not_recorded_and_nothing_migrates()
    {
        await _toolbox.StartAndMigrate();
        var backups = Path.Combine(_toolbox.DataDirectory, "backups");
        File.WriteAllText(backups, "eine Datei, wo der Ordner hingehört");

        await Assert.ThrowsAnyAsync<IOException>(() => _toolbox.StartAndMigrate("good"));

        Assert.DoesNotContain("good_items", await Tables());
        File.Delete(backups);
        await _toolbox.StartAndMigrate("good");
        Assert.Single(_toolbox.BackupNames());
    }

    [Theory]
    [InlineData("data")]
    [InlineData("data/nested")]
    [UnsupportedOSPlatform("windows")]
    public async Task Unwritable_data_directory_fails_with_path_and_uid(string relative)
    {
        Assert.SkipWhen(geteuid() == 0, "root darf überall schreiben");
        var locked = _toolbox.DataDirectory;
        _toolbox.DataDirectory = Path.Combine(Path.GetDirectoryName(locked)!, relative);
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var provider = _toolbox.Start();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestToolbox.Migrate(provider));

            Assert.Contains(_toolbox.DataDirectory, error.Message);
            Assert.Contains($"Benutzer-ID {geteuid()}", error.Message);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Readonly_database_file_fails_with_path_and_uid()
    {
        Assert.SkipWhen(geteuid() == 0, "root darf überall schreiben");
        Directory.CreateDirectory(_toolbox.DataDirectory);
        File.WriteAllBytes(_toolbox.DatabaseFile, []);
        File.SetUnixFileMode(_toolbox.DatabaseFile, UnixFileMode.UserRead);
        var provider = _toolbox.Start();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestToolbox.Migrate(provider));

        Assert.Contains(_toolbox.DatabaseFile, error.Message);
        Assert.Contains($"Benutzer-ID {geteuid()}", error.Message);
    }

    [Fact]
    public void Module_output_contains_no_ef_or_sqlite_runtime()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "module-src", "Toolbox.TestModule");

        var names = Directory.GetFiles(source, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetFileName(f));

        Assert.DoesNotContain(names, n => n.Contains("EntityFrameworkCore") || n.Contains("Sqlite", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SQLitePCL"));
    }

    private async Task StartAMinuteLater(params string[] modules)
    {
        _toolbox.Clock.Advance(TimeSpan.FromMinutes(1));
        await _toolbox.StartAndMigrate(modules);
    }

    private Task<List<string>> Tables()
        => TestToolbox.Query(_toolbox.DatabaseFile, "SELECT name FROM sqlite_master WHERE type = 'table'");

    private static void AssertUtc(DateTime expected, DateTime actual)
    {
        Assert.Equal(expected, actual);
        Assert.Equal(DateTimeKind.Utc, actual.Kind);
    }

    [DllImport("libc")]
    private static extern uint geteuid();
}
