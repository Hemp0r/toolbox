using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Installieren, Aktualisieren, Zurück und Entfernen, im laufenden Betrieb.</summary>
public sealed class ModuleInstallerTests : IDisposable
{
    private static readonly ModuleRules Everyone = new(true, true, [], []);
    private static readonly JobOwner Anna = new("anna");

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ModuleInstaller Installer => _factory.Services.GetRequiredService<ModuleInstaller>();

    private string Folder => Path.Combine(_factory.ModulesDirectory, "neu");

    private string Backups => Path.Combine(_factory.DataDirectory, "backups", "neu");

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
    }

    [Fact]
    public async Task Install_then_use()
    {
        var client = await _factory.CreateSessionClient("anna");
        await _factory.CreateSessionClient("bert");
        Assert.False(Directory.Exists(_factory.ModulesDirectory));
        var rules = new ModuleRules(true, false, [await _factory.UserId("anna")], []);
        await Done(Installer.Install(await Prepare("1.0.0"), rules, Anna));

        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        var other = await _factory.CreateSessionClient("bert");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync("/api/neu/version", Ct)).StatusCode);
        await using var agent = await _factory.CreateMcpClient("anna", "neu", write: false);
        Assert.Contains(await agent.ListToolsAsync(cancellationToken: Ct), tool => tool.Name == "neu_list");
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_factory.ModulesDirectory, ".neu")));
        Assert.Contains(_factory.LogMessages, line => line.Contains("neu") && line.Contains("1.0.0") && line.Contains("anna"));
    }

    [Fact]
    public async Task Update_under_load()
    {
        var client = await Installed("1.0.0");
        for (var i = 0; i < 20; i++)
            await AddNote(client, $"{i}");

        using var stop = new CancellationTokenSource();
        var seen = false;
        var before = 0;
        var after = 0;
        var callers = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var updated = Volatile.Read(ref seen);
                using var response = await client.GetAsync("/api/neu/version", Ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var version = await response.Content.ReadAsStringAsync(Ct);
                // Wer erst fragt, nachdem jemand die neue gesehen hat, bekommt nie mehr die alte.
                Assert.True(version == "1.1.0" || version == "1.0.0" && !updated, version);
                if (version == "1.1.0")
                    Volatile.Write(ref seen, true);
                Interlocked.Increment(ref version == "1.1.0" ? ref after : ref before);
            }
        })).ToList();
        // Auf Antworten warten statt auf die Uhr: Ein langsamer Rechner schafft in fester Zeit zu wenige.
        await Answers(() => Volatile.Read(ref before));
        await Done(Installer.Update(await Prepare("1.1.0", 2), Anna));
        await Answers(() => Volatile.Read(ref after));
        await stop.CancelAsync();
        await Task.WhenAll(callers);

        // Notizen aus derselben Millisekunde haben keine feste Reihenfolge.
        Assert.Equal(Enumerable.Range(0, 20), (await Notes(client)).Select(int.Parse).Order());
        Assert.StartsWith("pre-migration-", Path.GetFileName(Assert.Single(Directory.GetFiles(Backups))));
        var state = PackageState.Read(Folder)!;
        Assert.Equal(("1.1.0", "1.0.0", null), (state.Current!.Version, state.Previous!.Version, state.Pending));
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(Folder, "packages")).Length);

        async Task Answers(Func<int> count)
        {
            // Endet ein Aufrufer vorzeitig, ist er gescheitert, und sein Fehler sagt mehr als die Anzahl.
            for (var i = 0; i < 3000 && count() <= 40 && !callers.Exists(caller => caller.IsCompleted); i++)
                await Task.Delay(10, Ct);
            if (callers.Find(caller => caller.IsCompleted) is { } failed)
                await failed;
            Assert.True(count() > 40, $"{count()}");
        }
    }

    [Theory]
    [InlineData("migrate", "Code 1")]
    [InlineData("stand", "Stand 7")]
    [InlineData("start", "beim Start beendet")]
    [InlineData("info", "9.9.9")]
    [InlineData("tool", "Werkzeugname")]
    public async Task Failed_update_changes_nothing(string what, string error)
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "bleibt");
        var folders = Directory.GetFileSystemEntries(Path.Combine(Folder, "packages")).Order();
        _factory.ReplaceProcess = (launch, output) =>
        {
            if (launch.Module.Manifest!.Version.ToString() != "1.1.0")
                return null;
            var migrate = launch.Mode == ModuleProtocol.ModeMigrate;
            // Jede dieser Fassungen macht erst einmal die Daten kaputt.
            if (migrate && (what is "migrate" or "stand"))
                FakeProcess.WriteVersion(launch.Module.DataFolder, 7);
            return (what, migrate) switch
            {
                ("migrate", true) => new Ended(1),
                ("stand", true) => new Ended(0),
                ("start", false) => new Ended(1),
                ("info", false) => new FakeLauncher { Behaviors = [Behavior.WrongVersion] }.Start(launch, output),
                ("tool", false) => new InProcessLauncher(m => new BadToolName(m.Id), _factory.Clock).Start(launch, output),
                _ => null,
            };
        };

        await Installer.Update(await Prepare("1.1.0", 2), Anna);

        Assert.True(Installer.Job!.Done);
        Assert.Contains(error, Installer.Job.Error?.ToString());
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Equal(["bleibt"], await Notes(client));
        Assert.Null(PackageState.Read(Folder)!.Pending);
        Assert.Equal(folders, Directory.GetFileSystemEntries(Path.Combine(Folder, "packages")).Order());
        await using var agent = await _factory.CreateMcpClient("anna", "neu", write: false);
        Assert.NotEmpty(await agent.ListToolsAsync(cancellationToken: Ct));

        // Und danach klappt es noch.
        _factory.ReplaceProcess = null;
        await Done(Installer.Update(await Prepare("1.1.0", 2), Anna));
        Assert.Equal(["bleibt"], await Notes(client));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_after_a_failed_undo_never_keeps_damaged_data(bool readableAgain)
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "bleibt");
        _factory.ReplaceProcess = (launch, _) =>
        {
            if (launch.Mode != ModuleProtocol.ModeMigrate)
                return null;
            FakeProcess.WriteVersion(launch.Module.DataFolder, 7);
            SetBackupMode(TestFiles.Closed);
            return new Ended(1);
        };
        await Installer.Update(await Prepare("1.1.0", 2), Anna);
        _factory.ReplaceProcess = null;
        var broken = _factory.Services.GetRequiredService<ModuleCatalog>().Find("neu")!.Installed!;
        Assert.Contains("starte die Toolbox neu", broken.Error?.ToString());
        if (readableAgain)
            SetBackupMode(TestFiles.Open);

        await Installer.Remove("neu", deleteData: false, Anna);
        if (readableAgain)
        {
            Assert.Null(Installer.Job!.Error);
            await Done(Installer.Install(await Prepare("1.0.0"), Everyone, Anna));
            Assert.Equal(["bleibt"], await Notes(client));
            return;
        }
        Assert.Contains("pre-migration-", Installer.Job!.Error?.ToString());
        Assert.NotNull(PackageState.Read(Folder)!.Pending);
        // Wer die Daten nicht mehr will, kommt trotzdem weiter.
        await Done(Installer.Remove("neu", deleteData: true, Anna));
        Assert.Equal(["state.json"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));

        void SetBackupMode(UnixFileMode mode)
        {
            foreach (var file in Directory.GetFiles(Backups))
                TestFiles.SetMode(file, mode);
        }
    }

    [Fact]
    public async Task Skipped_version_stays_skipped_after_a_smaller_update()
    {
        await Installed("1.0.0");
        (PackageState.Read(Folder)! with { SkippedVersion = "1.4.0" }).Write(Folder);
        await Done(Installer.Update(await Prepare("1.3.0"), Anna));
        Assert.Equal("1.4.0", PackageState.Read(Folder)!.SkippedVersion);
        await Done(Installer.Update(await Prepare("1.4.0"), Anna));
        Assert.Null(PackageState.Read(Folder)!.SkippedVersion);
    }

    [Fact]
    public async Task Failed_install_leaves_nothing()
    {
        var client = await _factory.CreateSessionClient("anna");
        _factory.ReplaceProcess = (launch, _) => launch.Mode == ModuleProtocol.ModeServe ? new Ended(1) : null;
        await Installer.Install(await Prepare("1.0.0"), Everyone, Anna);
        Assert.Contains("beim Start beendet", Installer.Job!.Error?.ToString());
        Assert.False(Directory.Exists(Folder));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
        Assert.Null(_factory.Services.GetRequiredService<ModuleCatalog>().Find("neu"));
    }

    [Theory]
    [InlineData("core", "gehört schon zur Toolbox")]
    [InlineData("smaller", "Installiert ist schon 1.1.0")]
    [InlineData("same", "anderem Inhalt")]
    [InlineData("again", "schon installiert")]
    [InlineData("data", "Stand 2")]
    [InlineData("no-data", "Stand 2")]
    [InlineData("arch", "läuft nur auf")]
    [InlineData("foreign", "Modules__AllowUnprotected")]
    [InlineData("missing", "nicht installiert")]
    public async Task Refused_packages(string what, string error)
    {
        var client = await Installed("1.1.0", 2);
        await client.GetAsync("/api/neu/version", Ct);
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "arm64" : "amd64";
        var package = what switch
        {
            "core" => await Prepare("1.0.0", id: "good"),
            "smaller" => await Prepare("1.0.9", 2),
            "same" => await Prepare("1.1.0", 2, content: "anders", source: PackageOrigin.Upload),
            "again" => await Prepare("1.1.0", 2),
            "data" => await Prepare("1.2.0", 1),
            "no-data" => await Prepare("1.2.0", null),
            "arch" => await Prepare("1.2.0", 2, manifest: json => json["arch"] = arch),
            "foreign" => await Prepare("1.2.0", 2, source: PackageOrigin.Upload),
            _ => await Prepare("1.0.0", id: "fehlt"),
        };

        Action start = what == "core" ? () => Installer.Install(package, Everyone, Anna) : () => Installer.Update(package, Anna);
        var refused = Assert.Throws<RejectedException>(start);

        Assert.Equal(409, refused.Status);
        Assert.Contains(error, refused.Message);
        // Es gehört noch dem, der es gebracht hat.
        Assert.True(Directory.Exists(package.Folder));
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/neu/version", Ct));
    }

    [Fact]
    public async Task Back_to_the_previous_version()
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "bleibt");
        Assert.Contains("keine vorige", Refused(() => Installer.GoBack("neu", Anna)).Message);
        await Done(Installer.Update(await Prepare("1.1.0"), Anna));
        await Done(Installer.GoBack("neu", Anna));

        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Equal(["bleibt"], await Notes(client));
        var state = PackageState.Read(Folder)!;
        Assert.Equal(("1.0.0", null, "1.1.0"), (state.Current!.Version, state.Previous, state.SkippedVersion));
        Assert.Single(Directory.GetDirectories(Path.Combine(Folder, "packages")));

        await Done(Installer.Update(await Prepare("1.2.0", 2), Anna));
        Assert.Null(PackageState.Read(Folder)!.SkippedVersion);
        var refused = Refused(() => Installer.GoBack("neu", Anna));
        Assert.Equal(409, refused.Status);
        Assert.Contains("Sicherung", refused.Message);
    }

    [Fact]
    public async Task Remove_keeps_data()
    {
        var client = await Installed("1.0.0", 2);
        await AddNote(client, "bleibt");
        await Done(Installer.Remove("neu", deleteData: false, Anna));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
        Assert.False(_factory.ModuleIsRunning("neu"));
        Assert.Equal(["data", "state.json"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order());
        Assert.True(PackageState.Read(Folder)!.Removed);
        Assert.Equal(404, Refused(() => Installer.Remove("neu", deleteData: false, Anna)).Status);

        // Zu alt für die Daten, die noch da sind.
        var old = await Prepare("0.9.0", 1);
        Assert.Contains("Stand 2", Refused(() => Installer.Install(old, Everyone, Anna)).Message);
        await Done(Installer.Install(await Prepare("1.0.0", 2), Everyone, Anna));
        Assert.Equal(["bleibt"], await Notes(client));
    }

    [Fact]
    public async Task Failed_reinstall_keeps_the_old_data()
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "bleibt");
        await Done(Installer.Remove("neu", deleteData: false, Anna));
        _factory.ReplaceProcess = (launch, _) =>
        {
            FakeProcess.WriteVersion(launch.Module.DataFolder, 7);
            return new Ended(1);
        };
        await Installer.Install(await Prepare("1.1.0", 2), Everyone, Anna);
        Assert.NotNull(Installer.Job!.Error);
        Assert.Equal(new PackageState(null, null, null, true, null, PackageOrigin.Image), PackageState.Read(Folder));

        _factory.ReplaceProcess = null;
        await Done(Installer.Install(await Prepare("1.0.0"), Everyone, Anna));
        Assert.Equal(["bleibt"], await Notes(client));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remove_with_data_leaves_nothing(bool atOnce)
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "weg");
        await Done(Installer.Update(await Prepare("1.1.0", 2), Anna));
        Assert.True(Directory.Exists(Backups));
        await Done(Installer.Remove("neu", deleteData: atOnce, Anna));
        if (!atOnce)
            await Done(Installer.DeleteData("neu", Anna));

        // Der Vermerk bleibt, sonst käme ein Modul aus dem Image beim nächsten Start wieder.
        Assert.Equal(["state.json"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
        Assert.True(PackageState.Read(Folder)!.Removed);
        Assert.False(Installer.HasLeftovers("neu"));
        Assert.False(Directory.Exists(Backups));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_factory.ModulesDirectory, ".neu")));
        await _factory.WithDatabase(async db =>
        {
            Assert.False(await db.Modules.AnyAsync(m => m.ModuleId == "neu", Ct));
            Assert.False(await db.Grants.AnyAsync(g => g.ModuleId == "neu", Ct));
        });
        await Done(Installer.Install(await Prepare("1.0.0"), Everyone, Anna));
        Assert.Empty(await Notes(client));
    }

    [Fact]
    public async Task Only_one_job_at_a_time()
    {
        var client = await Installed("1.0.0");
        var gate = new TaskCompletionSource();
        _factory.ModuleGates["neu"] = gate.Task;
        var update = Installer.Update(await Prepare("1.1.0", 2), Anna);
        var second = await Prepare("1.2.0", 2);
        foreach (var start in (Action[])
            [() => Installer.Update(second, Anna), () => Installer.GoBack("neu", Anna), () => Installer.Remove("neu", true, Anna)])
            Assert.Equal(409, Assert.Throws<RejectedException>(start).Status);
        Assert.False(Installer.Job!.Done);
        Assert.Equal(("neu", "1.1.0"), (Installer.Job.ModuleId, Installer.Job.Version));
        gate.SetResult();
        await Done(update);
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/neu/version", Ct));
    }

    [Fact]
    public async Task Disabled_module_stays_off_after_an_update()
    {
        var client = await _factory.CreateAdminClient("anna");
        await Done(Installer.Install(await Prepare("1.0.0"), Everyone with { Enabled = false }, Anna));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
        await Done(Installer.Update(await Prepare("1.1.0", 2), Anna));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
        Assert.False(_factory.ModuleIsRunning("neu"));

        (await client.PutAsJsonAsync("/api/modules/neu/access", Everyone, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/neu/version", Ct));
    }

    [Fact]
    public async Task Page_without_a_process_is_installed()
    {
        _factory.CreateAnonymousClient().Dispose();
        await Done(Installer.Install(await Prepare("1.0.0", null, manifest: json => { json.Remove("run"); json.Remove("heavy"); }), Everyone, Anna));
        Assert.True(_factory.Services.GetRequiredService<ModuleCatalog>().Find("neu")!.IsActive);
        Assert.Equal(0, _factory.ModuleStarts);
    }

    [Fact]
    public async Task Foreign_folder_is_not_touched()
    {
        _factory.CreateAnonymousClient().Dispose();
        Directory.CreateDirectory(Path.Combine(Folder, "data"));
        await File.WriteAllTextAsync(Path.Combine(Folder, "data", "module.db"), "wichtig", Ct);
        var package = await Prepare("1.0.0");
        Assert.Contains("state.json", Refused(() => Installer.Install(package, Everyone, Anna)).Message);
        Assert.Equal("wichtig", await File.ReadAllTextAsync(Path.Combine(Folder, "data", "module.db"), Ct));
    }

    [Fact]
    public async Task Toolbox_stopping_during_an_update_restores_the_old_state()
    {
        var client = await Installed("1.0.0");
        await AddNote(client, "bleibt");
        _factory.ReplaceProcess = (launch, output) => launch.Mode == ModuleProtocol.ModeServe
            ? new FakeLauncher { Behaviors = [Behavior.NeverReady] }.Start(launch, output) : null;
        var update = Installer.Update(await Prepare("1.1.0", 2), Anna);
        for (var i = 0; i < 500 && Installer.Job!.Step != JobStep.Starting; i++)
            await Task.Delay(10, Ct);
        Assert.Equal(2, Data());
        await Installer.StopAsync(Ct);
        await update;
        Assert.Contains("beendet", Installer.Job!.Error?.ToString());
        Assert.Equal(1, Data());
        Assert.Null(PackageState.Read(Folder)!.Pending);
        Refused(() => Installer.Remove("neu", false, Anna));

        int? Data() => ModuleData.ReadVersion(_factory.Services.GetRequiredService<ModuleCatalog>().Find("neu")!.Installed!);
    }

    [Fact]
    public async Task Update_loads_programs_while_the_old_version_answers()
    {
        var server = new ProgramServer();
        using var factory = new ToolboxFactory
        {
            ReplaceServices = services => services.AddSingleton(new HttpsDownload(server, server, TimeProvider.System)),
        };
        var client = await factory.CreateSessionClient("anna");
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        await installer.Install(await Prepare("1.0.0"), Everyone, Anna);

        // Eine Datei, die nicht stimmt, ändert nichts.
        server.Content = "falsch";
        await installer.Update(await Prepare("1.1.0"), Anna);
        Assert.Contains("„tool“", installer.Job!.Error?.ToString());
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(factory.ModulesDirectory, ".neu")));

        server.Content = "hallo";
        var gate = new TaskCompletionSource();
        server.Gate = gate.Task;
        var update = installer.Update(await Prepare("1.1.0"), Anna);
        for (var i = 0; i < 500 && installer.Job!.Step != JobStep.Downloading; i++)
            await Task.Delay(10, Ct);
        Assert.Equal(JobStep.Downloading, installer.Job!.Step);
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        gate.SetResult();
        await update;
        Assert.Null(installer.Job.Error);
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Equal(["hallo"], Programs());

        // Unverändert kommt es aus dem bisherigen Paket.
        var requests = server.Requests;
        await installer.Update(await Prepare("1.2.0"), Anna);
        Assert.Null(installer.Job.Error);
        Assert.Equal(requests, server.Requests);
        Assert.Equal(["hallo", "hallo"], Programs());

        // Fehlt die eigene Architektur, beginnt gar kein Auftrag.
        var other = await Prepare("1.3.0", "andere");
        Assert.Contains("„tool“ gibt es nicht für", Refused(() => installer.Update(other, Anna)).Message);

        string[] Programs() => [.. Directory.GetFiles(factory.ModulesDirectory, "tool", SearchOption.AllDirectories).Select(File.ReadAllText)];

        Task<PreparedPackage> Prepare(string version, string? arch = null)
            => factory.Services.GetRequiredService<PackageStore>().PrepareAsync(TestPackages.Zip(_zips, "neu", version, manifest: json =>
            {
                var own = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "amd64" : "arm64";
                if (version != "1.0.0")
                    json["downloads"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "tool", ["arch"] = arch is null ? own : own == "amd64" ? "arm64" : "amd64",
                        ["url"] = "https://example.com/tool", ["size"] = 5,
                        ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("hallo"u8)),
                    });
            }), PackageOrigin.Image, NetworkReach.Anywhere, Ct);
    }

    private sealed class ProgramServer : HttpMessageHandler
    {
        public string Content { get; set; } = "";

        public Task Gate { get; set; } = Task.CompletedTask;

        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            await Gate.WaitAsync(ct);
            return new HttpResponseMessage { Content = new StringContent(Content), RequestMessage = request };
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public async Task Database_in_use_is_checked_once_the_module_stands(int? dataVersion)
    {
        var client = await Installed("1.0.0", 2);
        await AddNote(client, "bleibt");
        var package = await Prepare("1.1.0", dataVersion);
        Task update;
        // Damit der Auftrag erst weitergeht, wenn die Sperre weg ist.
        await using (await _factory.Services.GetRequiredService<ModuleProcesses>().HoldAsync("neu", Ct))
            // Gesperrt, wie es SQLite unter macOS beim Schreiben tut.
            using (new FileStream(Path.Combine(Folder, "data", "module.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                update = Installer.Update(package, Anna);
        await update;
        Assert.Contains("Stand 2", Installer.Job!.Error?.ToString());
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Equal(["bleibt"], await Notes(client));
    }

    [Fact]
    public async Task Update_of_a_module_that_is_still_being_set_up()
    {
        var gate = new TaskCompletionSource();
        using var factory = new ToolboxFactory
        {
            Packages = ["neu"], WaitForModules = false, ModuleGates = { ["neu"] = gate.Task },
        };
        var client = await factory.CreateSessionClient("anna");
        var processes = factory.Services.GetRequiredService<ModuleProcesses>();
        for (var i = 0; i < 500 && processes.StateOf("neu") != ModuleState.Starting; i++)
            await Task.Delay(10, Ct);
        var package = await factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_zips, "neu", "1.1.0", 2), PackageOrigin.Image, NetworkReach.Anywhere, Ct);
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        var update = installer.Update(package, Anna);
        gate.SetResult();
        await update;
        Assert.Null(installer.Job!.Error);
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/neu/version", Ct));
        // Wer die alte Version noch einrichten wollte, lässt es jetzt bleiben.
        await Task.Delay(300, Ct);
        Assert.DoesNotContain(factory.LogMessages, line => line.Contains("could not be set up"));
    }

    private async Task<HttpClient> Installed(string version, int? dataVersion = 1)
    {
        var client = await _factory.CreateSessionClient("anna");
        await Done(Installer.Install(await Prepare(version, dataVersion), Everyone, Anna));
        return client;
    }

    private Task<PreparedPackage> Prepare(
        string version, int? dataVersion = 1, string id = "neu", string content = "",
        PackageOrigin? source = null, Action<JsonObject>? manifest = null)
        => _factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_zips, id, version, dataVersion, content, manifest), source ?? PackageOrigin.Image, NetworkReach.Anywhere, Ct);

    private async Task Done(Task job)
    {
        await job.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Null(Installer.Job!.Error);
        Assert.True(Installer.Job.Done);
    }

    /// <summary>Abgelehnt wird sofort, nicht erst im Auftrag.</summary>
    private static RejectedException Refused(Action start) => Assert.Throws<RejectedException>(start);

    private static async Task AddNote(HttpClient client, string text)
        => (await client.PostAsync("/api/neu/notes", new StringContent(text), Ct)).EnsureSuccessStatusCode();

    private static async Task<string[]> Notes(HttpClient client)
        => [.. (await client.GetFromJsonAsync<JsonElement>("/api/neu/notes", Ct)).EnumerateArray()
            .Select(note => note.GetProperty("text").GetString()!)];

    /// <summary>Ein Prozess, der schon wieder weg ist.</summary>
    internal sealed class Ended(int code) : IModuleProcess
    {
        public Task<int> Exited { get; } = Task.FromResult(code);

        public void RequestStop()
        {
        }

        public void Kill()
        {
        }
    }

    private sealed class BadToolName(string id) : IModule
    {
        public string Id => id;

        public void ConfigureServices(IServiceCollection services, IConfiguration config)
        {
        }

        public void MapEndpoints(RouteGroupBuilder group)
        {
        }

        public void MapTools(ModuleTools tools) => tools.Read("andere_list", "Test", () => "x");
    }
}
