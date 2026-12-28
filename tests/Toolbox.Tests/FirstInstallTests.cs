using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Was im Image liegt und noch nie installiert war, ist nach dem Start da.</summary>
public sealed class FirstInstallTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Image => Path.Combine(_temp, "image");

    private string Data => Path.Combine(_temp, "server", "data");

    private string Modules => Path.Combine(_temp, "server", "module");

    private string Folder => Path.Combine(Modules, "snippets");

    public FirstInstallTests() => Directory.CreateDirectory(Image);

    public void Dispose()
    {
        if (Directory.Exists(Modules))
            TestFiles.SetMode(Modules, TestFiles.Open);
        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task New_server_has_snippets_for_everyone()
    {
        PackageModules.Zip(Image, "snippets");
        using var factory = Start();
        var client = await factory.CreateSessionClient("bert");

        Assert.Equal(HttpStatusCode.Created, (await Send(client)).StatusCode);
        Assert.Equal("hallo", await client.GetStringAsync("/api/snippets/latest/raw", Ct));
        Assert.Contains("/api/snippets/{id}", await client.GetStringAsync("/openapi/modules/snippets.json", Ct));
        var state = PackageState.Read(Folder)!;
        Assert.Equal((PackageModules.Version("snippets"), PackageSource.Image), (state.Current!.Version, state.Current.Source));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Modules, ".neu")));
        // In Tests gibt es keinen Starter, also auch keinen Schutz. Das steht gleich beim ersten Start im Log.
        Assert.Contains(factory.LogMessages, line => line.Contains("only isolates modules in part") && line.Contains("snippets"));
    }

    [Fact]
    public async Task Snippets_are_there_from_the_first_request()
    {
        PackageModules.Zip(Image, "snippets");
        var gate = new TaskCompletionSource();
        using var factory = Start(wait: false, gate: gate.Task);
        var client = await factory.CreateSessionClient("anna");
        // Das Modul startet noch. Die Anfrage wartet darauf, statt 404 zu bekommen.
        var first = client.GetAsync("/api/snippets", Ct);
        await Task.Delay(200, Ct);
        Assert.False(first.IsCompleted);
        gate.SetResult();
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
    }

    [Fact]
    public async Task Existing_rules_stay()
    {
        using (var before = Start())
        {
            await before.CreateSessionClient("anna");
            await before.SetModule("snippets", disabled: true, restricted: true);
        }
        PackageModules.Zip(Image, "snippets");
        using var factory = Start(wait: false);
        var client = await factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/snippets", Ct)).StatusCode);
        Assert.NotNull(PackageState.Read(Folder)!.Current);
        await factory.WithDatabase(async db =>
        {
            var rule = await db.Modules.SingleAsync(m => m.ModuleId == "snippets", Ct);
            Assert.Equal((true, true), (rule.Disabled, rule.Restricted));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removed_module_stays_away(bool deleteData)
    {
        PackageModules.Zip(Image, "snippets");
        using (var first = Start())
        {
            Assert.Equal(HttpStatusCode.Created, (await Send(await first.CreateSessionClient("anna"))).StatusCode);
            var installer = first.Services.GetRequiredService<ModuleInstaller>();
            Assert.Null((await installer.Remove("snippets", deleteData, new JobOwner("anna"))).Error);
            Assert.Equal(!deleteData, Directory.Exists(Path.Combine(Folder, "data")));
            Assert.Equal(deleteData ? 0 : 1, first.Services.GetRequiredService<PackageViews>().Leftovers().Count);
        }

        for (var round = 0; round < 2; round++)
        {
            using var again = Start();
            var client = await again.CreateSessionClient("anna");
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/snippets", Ct)).StatusCode);
            Assert.True(PackageState.Read(Folder)!.Removed);
        }

        // Über die Verwaltung kommt es wieder.
        using var last = Start();
        var user = await last.CreateSessionClient("anna");
        var store = last.Services.GetRequiredService<PackageStore>();
        await last.Services.GetRequiredService<ImageUpdates>().ExecuteTask!.WaitAsync(Ct);
        Assert.Equal("snippets", Assert.Single(last.Services.GetRequiredService<PackageViews>().Installable()).Id);
        var package = await store.PrepareAsync(store.Image.Single().File, PackageOrigin.Image, NetworkReach.Anywhere, Ct);
        Assert.Null((await last.Services.GetRequiredService<ModuleInstaller>()
            .Install(package, new ModuleRules(true, true, [], []), new JobOwner("anna"))).Error);
        var latest = await user.GetAsync("/api/snippets/latest/raw", Ct);
        Assert.Equal(deleteData ? HttpStatusCode.NotFound : HttpStatusCode.OK, latest.StatusCode);
    }

    [Theory]
    [InlineData("rights")]
    [InlineData("downloads")]
    public async Task Package_with_rights_waits_for_an_admin(string what)
    {
        TestPackages.Zip(Image, "neu", manifest: json => json[what] = what == "rights"
            ? new JsonArray("network")
            : new JsonArray(new JsonObject
            {
                ["name"] = "qpdf", ["arch"] = "amd64", ["url"] = "https://example.com/qpdf.zip",
                ["sha256"] = new string('0', 64), ["size"] = 1,
            }));
        using var factory = Start();
        var client = await factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/ping", Ct)).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(Modules, "neu")));
        await factory.Services.GetRequiredService<ImageUpdates>().ExecuteTask!.WaitAsync(Ct);
        Assert.Equal("neu", Assert.Single(factory.Services.GetRequiredService<PackageViews>().Installable()).Id);
        // Auch keine Regel: Bei der Installation fragt die Seite danach.
        await factory.WithDatabase(async db => Assert.False(await db.Modules.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Downloads_for_other_systems_do_not_count()
    {
        TestPackages.Zip(Image, "neu", manifest: json => json["downloads"] = new JsonArray(new JsonObject
        {
            ["name"] = "qpdf", ["arch"] = "amd64", ["os"] = "windows", ["url"] = "https://example.com/qpdf.zip",
            ["sha256"] = new string('0', 64), ["size"] = 1,
        }));
        using var factory = Start();
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal("pong", await client.GetStringAsync("/api/neu/ping", Ct));
    }

    [Theory]
    [InlineData("kein zip")]
    [InlineData("ohne run")]
    public async Task Broken_package_does_not_stop_the_start(string how)
    {
        if (how == "kein zip")
            await File.WriteAllTextAsync(Path.Combine(Image, "a.zip"), "kein zip", Ct);
        else
            TestPackages.Zip(Image, "aaa", manifest: json => json["run"] = "fehlt.dll");
        PackageModules.Zip(Image, "snippets");
        using var factory = Start();
        var client = await factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.Created, (await Send(client)).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(Modules, "aaa")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Modules, ".neu")));
    }

    [Fact]
    public async Task Full_disk_does_not_stop_the_start()
    {
        PackageModules.Zip(Image, "snippets");
        Directory.CreateDirectory(Modules);
        TestFiles.SetMode(Modules, TestFiles.ReadOnlyFolder);
        using (var factory = Start())
        {
            var client = await factory.CreateSessionClient("anna");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/snippets", Ct)).StatusCode);
            Assert.Contains(factory.LogMessages, line => line.Contains("snippets") && line.Contains("next start"));
        }

        // Ist wieder Platz, holt es der nächste Start nach.
        TestFiles.SetMode(Modules, TestFiles.Open);
        using var second = Start();
        Assert.Equal(HttpStatusCode.Created, (await Send(await second.CreateSessionClient("anna"))).StatusCode);
    }

    [Fact]
    public async Task Unreadable_package_folder_does_not_stop_the_start()
    {
        PackageModules.Zip(Image, "snippets");
        TestFiles.SetMode(Image, TestFiles.Closed);
        try
        {
            using var factory = Start();
            var client = await factory.CreateSessionClient("anna");

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);
            Assert.Contains(factory.LogMessages, line => line.Contains(Image));
        }
        finally
        {
            TestFiles.SetMode(Image, TestFiles.Open);
        }
    }

    [Fact]
    public async Task Unknown_files_are_left_alone()
    {
        PackageModules.Zip(Image, "snippets");
        Directory.CreateDirectory(Path.Combine(Folder, "data"));
        var file = Path.Combine(Folder, "data", "module.db");
        await File.WriteAllTextAsync(file, "wichtig", Ct);
        using var factory = Start();
        await factory.CreateSessionClient("anna");

        Assert.Equal("wichtig", await File.ReadAllTextAsync(file, Ct));
        Assert.Equal(["data"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
        Assert.Contains(factory.LogMessages, line => line.Contains(Folder));
    }

    [Fact]
    public async Task Module_of_the_core_keeps_its_name()
    {
        TestPackages.Zip(Image, "good");
        using var factory = Start();
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal("pong", await client.GetStringAsync("/api/good/ping", Ct));
        Assert.False(Directory.Exists(Path.Combine(Modules, "good")));
    }

    [Fact]
    public async Task Only_the_newest_version_is_installed()
    {
        foreach (var version in (string[])["1.9.0", "1.10.0", "1.2.0"])
            TestPackages.Zip(Image, "neu", version);
        using var factory = Start();
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal("1.10.0", await client.GetStringAsync("/api/neu/version", Ct));
        Assert.Null(PackageState.Read(Path.Combine(Modules, "neu"))!.Previous);
    }

    [Fact]
    public async Task Second_start_unpacks_nothing_again()
    {
        PackageModules.Zip(Image, "snippets");
        using (var first = Start())
            await first.CreateSessionClient("anna");
        var steps = new List<string>();
        using var second = Start(afterStep: steps.Add);
        await second.CreateSessionClient("anna");
        Assert.Empty(steps);
    }

    /// <summary>Der Ordner, wie er nach jedem Schritt war, ist der eines Servers, der genau dann starb.</summary>
    [Fact]
    public async Task Dying_at_any_step_is_repaired_by_the_next_start()
    {
        PackageModules.Zip(Image, "snippets");
        var copies = new List<string>();
        using (var factory = Start(afterStep: step => copies.Add(Copy(step))))
            await factory.CreateSessionClient("anna");
        Assert.Equal(["rule", "unpacked", "package", "state"], copies.Select(Path.GetFileName));

        foreach (var copy in copies)
        {
            using var next = Start(server: copy);
            var client = await next.CreateSessionClient("bert");
            Assert.Equal(HttpStatusCode.Created, (await Send(client)).StatusCode);
            var modules = Path.Combine(copy, "module");
            Assert.Single(Directory.GetDirectories(Path.Combine(modules, "snippets", "packages")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(modules, ".neu")));
        }
    }

    private ToolboxFactory Start(
        string? server = null, bool wait = true, Task? gate = null, Action<string>? afterStep = null)
    {
        var factory = new ToolboxFactory(dataDirectory: server is null ? Data : Path.Combine(server, "data"))
        {
            ModulesDirectory = server is null ? Modules : Path.Combine(server, "module"),
            AllowInstalledModules = false,
            WaitForModules = wait,
            Settings = { ["Modules:Packages"] = Image },
        };
        if (gate is not null)
            factory.ModuleGates["snippets"] = gate;
        if (afterStep is not null)
            factory.ReplaceServices = services => services.AddSingleton(provider =>
            {
                var install = ActivatorUtilities.CreateInstance<FirstInstall>(provider);
                install.AfterStep = afterStep;
                return install;
            });
        return factory;
    }

    private string Copy(string step)
    {
        var source = Path.Combine(_temp, "server");
        var target = Path.Combine(_temp, "kopien", step);
        foreach (var folder in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, folder)));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        return target;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client)
        => client.PostAsync("/api/snippets", new StringContent("hallo"), Ct);
}
