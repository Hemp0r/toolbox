using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Was ein neues Image an Paketen mitbringt.</summary>
public sealed class ImageUpdatesTests : IDisposable
{
    private readonly string _image = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory;

    public ImageUpdatesTests()
        => _factory = new ToolboxFactory { Packages = ["probe"], Settings = { ["Modules:Packages"] = _image } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => Path.Combine(_factory.ModulesDirectory, "probe");

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_image, recursive: true);
    }

    [Fact]
    public async Task Newer_version_comes_by_itself()
    {
        Add("1.1.0", dataVersion: 2);
        Assert.Equal("1.1.0", await VersionAfterUpdates());
        Assert.Equal("1.0.0", PackageState.Read(Folder)!.Previous!.Version);
    }

    [Fact]
    public async Task Same_version_with_other_content_is_replaced()
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe", manifest: json => json.Remove("cleanupHours"));
        var older = new InstalledVersion("0.9.0", PackageSource.Image, new string('a', 64));
        var state = PackageState.Read(Folder)!;
        (state with { Previous = older }).Write(Folder);
        Directory.CreateDirectory(Path.Combine(Folder, "packages", older.FolderName));

        Add("1.0.0", content: "neu gebaut");
        Assert.Equal("1.0.0", await VersionAfterUpdates());
        var after = PackageState.Read(Folder)!;
        Assert.NotEqual(state.Current!.Content, after.Current!.Content);
        Assert.Equal(older, after.Previous);
        Assert.Equal(new[] { older.FolderName, after.Current.FolderName }.Order(),
            Directory.GetDirectories(Path.Combine(Folder, "packages")).Select(Path.GetFileName).Order());

        // Beim nächsten Start ist nichts mehr zu tun.
        using var again = new ToolboxFactory { ModulesDirectory = _factory.ModulesDirectory, Settings = { ["Modules:Packages"] = _image } };
        await again.CreateSessionClient("anna");
        await Updates(again);
        Assert.Null(again.Services.GetRequiredService<ModuleInstaller>().Job);
    }

    [Theory]
    [InlineData("rights")]
    [InlineData("downloads")]
    [InlineData("skipped")]
    [InlineData("older")]
    [InlineData("uploaded")]
    [InlineData("removed")]
    [InlineData("missing")]
    [InlineData("community")]
    public async Task Otherwise_it_waits_for_the_admin(string why)
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe", why == "uploaded" ? "upload" : "image",
            json => json.Remove("cleanupHours"));
        var state = PackageState.Read(Folder)!;
        if (why == "skipped")
            state = state with { SkippedVersion = "1.1.0" };
        // Auch nicht mit höherer Version: Das Modul ist von jemand anderem.
        if (why == "community")
            state = state with
            {
                Current = state.Current! with { Source = PackageSource.Community, Address = "https://example.com/berta/x" },
            };
        if (why == "removed")
            state = new PackageState(null, null, null, true, null);
        state.Write(Folder);
        if (why is "uploaded" or "community")
            _factory.Settings["Modules:AllowUnprotected"] = "true";
        Add(why switch { "older" => "0.9.0", "uploaded" => "1.0.0", _ => "1.1.0" }, id: why == "missing" ? "andere" : "probe",
            content: "anders", manifest: json =>
            {
                if (why == "rights")
                    json["rights"] = new JsonArray("network");
                if (why == "downloads")
                    json["downloads"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "qpdf", ["arch"] = "amd64", ["url"] = "https://example.com/qpdf.zip",
                        ["sha256"] = new string('0', 64), ["size"] = 1,
                    });
            });
        await _factory.CreateSessionClient("anna");
        await Updates(_factory);
        Assert.Null(_factory.Services.GetRequiredService<ModuleInstaller>().Job);
        Assert.Equal(state, PackageState.Read(Folder));
        if (why == "community")
            Assert.Null(_factory.Services.GetRequiredService<PackageViews>().Describe(
                _factory.Services.GetRequiredService<ModuleCatalog>().Find("probe")!.Installed!).Available);
        // Der Admin sieht es trotzdem.
        Assert.Single(_factory.Services.GetRequiredService<PackageStore>().Image);
    }

    [Fact]
    public async Task Higher_version_than_the_skipped_one_comes()
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe", manifest: json => json.Remove("cleanupHours"));
        (PackageState.Read(Folder)! with { SkippedVersion = "1.1.0" }).Write(Folder);
        Add("1.2.0");
        Assert.Equal("1.2.0", await VersionAfterUpdates());
    }

    /// <summary>VORLÄUFER 1.1: So kommt eine Toolbox mit Snippets 1.1.0 ohne einen Admin zu Vertrag 1.0.</summary>
    [Fact]
    public async Task Snippets_with_contract_1_1_are_updated_from_the_image()
    {
        PackageModules.Install(_factory.ModulesDirectory, "snippets", change: json =>
        {
            json["version"] = "1.1.0";
            json["contract"] = "1.1";
        });
        var snippets = Path.Combine(_factory.ModulesDirectory, "snippets");
        using (var before = new ToolboxFactory(dataDirectory: _factory.DataDirectory) { ModulesDirectory = _factory.ModulesDirectory })
        {
            var berta = await before.CreateSessionClient("berta");
            (await berta.PostAsync("/api/snippets", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();
            Assert.Equal("1.1.0", PackageState.Read(snippets)!.Current!.Version);
        }

        PackageModules.Zip(_image, "snippets");
        var client = await _factory.CreateSessionClient("berta");
        await Updates(_factory);

        Assert.Null(_factory.Services.GetRequiredService<ModuleInstaller>().Job?.Error);
        var installed = _factory.Services.GetRequiredService<ModuleCatalog>().Find("snippets")!.Installed!;
        Assert.Equal(("1.2.0", "1.1.0"), (installed.State!.Current!.Version, installed.State.Previous!.Version));
        Assert.Equal((null, 1), (installed.Error, installed.Manifest!.DataVersion));
        Assert.Contains("bleibt", await client.GetStringAsync("/api/snippets", Ct));
    }

    [Fact]
    public async Task Broken_package_does_not_stop_the_others()
    {
        await File.WriteAllTextAsync(Path.Combine(_image, "a.zip"), "kein zip", Ct);
        Add("1.1.0");
        Assert.Equal("1.1.0", await VersionAfterUpdates());
        Assert.Contains(_factory.LogMessages, line => line.Contains("a.zip"));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_factory.ModulesDirectory, ".neu")));
    }

    [Fact]
    public async Task Toolbox_answers_meanwhile()
    {
        var gate = new TaskCompletionSource();
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"], WaitForModules = false, Settings = { ["Modules:Packages"] = _image },
            ModuleGates = { ["probe"] = gate.Task },
        };
        Add("1.1.0", dataVersion: 2);
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal("pong", await client.GetStringAsync("/api/good/ping", Ct));
        Assert.False(Updates(factory).IsCompleted);
        gate.SetResult();
        await Updates(factory);
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/probe/version", Ct));
    }

    [Fact]
    public async Task Shutdown_cancels_an_image_update()
    {
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"], WaitForModules = false, Settings = { ["Modules:Packages"] = _image },
        };
        factory.ReplaceProcess = (launch, output) => launch.Mode == ModuleProtocol.ModeServe && launch.Module.Manifest!.Version == new Version(1, 1, 0)
            ? new FakeLauncher { Behaviors = [Behavior.NeverReady] }.Start(launch, output) : null;
        Add("1.1.0", dataVersion: 2);
        await factory.CreateSessionClient("anna");
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        for (var i = 0; i < 1000 && installer.Job?.Step != JobStep.Starting; i++)
            await Task.Delay(10, Ct);
        Assert.Equal(JobStep.Starting, installer.Job!.Step);

        // Der Host beendet seine Dienste nacheinander, die zuletzt gestarteten zuerst.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        await factory.Services.GetRequiredService<ImageUpdates>().StopAsync(limit.Token);
        await installer.StopAsync(limit.Token);

        Assert.False(limit.IsCancellationRequested);
        Assert.Contains("beendet", installer.Job!.Error?.ToString());
        var state = PackageState.Read(Path.Combine(factory.ModulesDirectory, "probe"))!;
        Assert.Equal("1.0.0", state.Current!.Version);
        Assert.Null(state.Pending);
    }

    [Fact]
    public async Task Without_packages_in_the_image_nothing_is_created()
    {
        using var factory = new ToolboxFactory { Settings = { ["Modules:Packages"] = _image } };
        await factory.CreateSessionClient("anna");
        await Updates(factory);
        Assert.False(Directory.Exists(factory.ModulesDirectory));
    }

    private void Add(
        string version, int? dataVersion = 1, string id = "probe", string content = "", Action<JsonObject>? manifest = null)
        => TestPackages.Zip(_image, id, version, dataVersion, content, manifest);

    private async Task<string> VersionAfterUpdates()
    {
        var client = await _factory.CreateSessionClient("anna");
        await Updates(_factory);
        Assert.Null(_factory.Services.GetRequiredService<ModuleInstaller>().Job?.Error);
        return await client.GetStringAsync("/api/probe/version", Ct);
    }

    private static Task Updates(ToolboxFactory factory)
        => factory.Services.GetRequiredService<ImageUpdates>().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Ct);
}
