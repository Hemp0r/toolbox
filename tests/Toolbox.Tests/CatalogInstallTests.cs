using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using CatalogLoad = Toolbox.Client.CatalogLoad;
using CatalogView = Toolbox.Client.CatalogView;
using PackagePreview = Toolbox.Client.PackagePreview;
using PackageSource = Toolbox.Client.PackageSource;

namespace Toolbox.Tests;

/// <summary>Module aus dem Katalog ansehen, installieren und aktualisieren, über dieselbe API wie die Seite.</summary>
public sealed class CatalogInstallTests : IAsyncLifetime
{
    private static readonly ModuleRules Everyone = new(true, true, [], []);

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly List<ToolboxFactory> _factories = [];
    private FakeCatalog _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Image => Path.Combine(_zips, "image");

    public async ValueTask InitializeAsync() => _server = await FakeCatalog.StartAsync();

    public async ValueTask DisposeAsync()
    {
        _factories.ForEach(factory => factory.Dispose());
        await _server.DisposeAsync();
        Directory.Delete(_zips, recursive: true);
    }

    [Fact]
    public async Task Offer_becomes_an_installed_module()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"), name: "Wetter", description: "Wetter für deinen Ort");
        var (factory, admin) = await Start();

        var offer = Assert.Single((await Catalog(admin)).Offers);
        Assert.Equal(("wetter", "Wetter", "Wetter für deinen Ort", "1.0.0", null, null),
            (offer.Id, offer.Name, offer.Description, offer.Version, offer.Installed, offer.Note));
        // Neues ist kein Update.
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);

        var package = await Load(admin, "wetter", "1.0.0");
        Assert.Equal(("wetter", "1.0.0", PackageSource.Catalog, null, null),
            (package.Id, package.Version, package.Source, package.Installed, package.Error));
        await admin.InstallModuleAsync(package, Everyone, Ct);
        await Finished(admin);

        var berta = await factory.CreateSessionClient("berta");
        Assert.Equal("1.0.0", await berta.GetStringAsync("/api/wetter/version", Ct));
        Assert.Equal(Host.Packages.PackageSource.Catalog, State(factory, "wetter").Current!.Source);
        var module = (await admin.GetModuleOverviewAsync(Ct)).Modules.Single(m => m.Id == "wetter");
        Assert.Equal(PackageSource.Catalog, module.Package!.Source);
        var view = await Catalog(admin);
        Assert.Empty(view.Offers);
        Assert.Null(view.Load);
        AssertNothingLeft(factory);

        // Auch nach einem Neustart läuft es, ohne den Katalog.
        using var again = new ToolboxFactory(dataDirectory: factory.DataDirectory) { ModulesDirectory = factory.ModulesDirectory };
        var client = await again.CreateSessionClient("berta");
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/wetter/version", Ct));
    }

    [Fact]
    public async Task Update_keeps_the_data_and_goes_back()
    {
        // Höher als alles, was es von Snippets geben wird.
        const string next = "99.0.0";
        var first = PackageModules.Version("snippets");
        PackageModules.Zip(Image, "snippets");
        _server.Offer("snippets", next, PackageModules.Zip(_zips, "snippets", next));
        var (factory, admin) = await Start();
        var berta = await factory.CreateSessionClient("berta");
        (await berta.PostAsync("/api/snippets", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();

        Assert.Equal(first, Assert.Single((await Catalog(admin)).Offers).Installed);
        Assert.Equal(1, (await admin.GetMeAsync(Ct)).Updates);
        var package = await Load(admin, "snippets", next);
        Assert.Equal((first, null), (package.Installed, package.Error));
        await admin.UpdateModuleAsync(package, Ct);
        await Finished(admin);
        Assert.Equal((next, first), (State(factory, "snippets").Current!.Version, State(factory, "snippets").Previous!.Version));
        Assert.Contains("bleibt", await berta.GetStringAsync("/api/snippets", Ct));
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);

        await admin.GoBackAsync("snippets", Ct);
        await Finished(admin);
        Assert.Contains("bleibt", await berta.GetStringAsync("/api/snippets", Ct));
        Assert.Equal(Host.Packages.PackageSource.Image, State(factory, "snippets").Current!.Source);
        // Wählbar bleibt sie, aber daran erinnert niemand: Der Admin wollte sie gerade nicht.
        Assert.Equal((next, first), Assert.Single((await Catalog(admin)).Offers) is var offer ? (offer.Version, offer.Installed) : default);
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
        await admin.UpdateModuleAsync(await Load(admin, "snippets", next), Ct);
        await Finished(admin);
        Assert.Equal(next, State(factory, "snippets").Current!.Version);
    }

    [Fact]
    public async Task Nothing_updates_by_itself()
    {
        _server.Offer("probe", "1.1.0", Zip("probe", "1.1.0"));
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, _) = await Start(packages: ["probe"]);
        for (var day = 1; day <= 3; day++)
        {
            var before = _server.ListRequests;
            // In Schritten: Ein einzelner Sprung ginge verloren, solange der Dienst noch mit der letzten Abfrage beschäftigt ist.
            for (var i = 0; i < 500 && _server.ListRequests == before; i++)
            {
                factory.Clock.Advance(TimeSpan.FromHours(1));
                await Task.Delay(10, Ct);
            }
            Assert.True(_server.ListRequests > before);
        }
        Assert.Null(factory.Services.GetRequiredService<ModuleInstaller>().Job);
        Assert.Equal("1.0.0", State(factory, "probe").Current!.Version);
        Assert.DoesNotContain(_server.Requests, request => request.Path.StartsWith("/pakete/"));
    }

    [Theory]
    [InlineData("sha256", "Prüfsumme")]
    [InlineData("larger", "größer")]
    [InlineData("smaller", "kleiner")]
    [InlineData("id", "Eintrag in der Liste")]
    [InlineData("version", "Eintrag in der Liste")]
    [InlineData("contract", "1.7")]
    [InlineData("arch", "Eintrag in der Liste")]
    [InlineData("no-zip", "ZIP")]
    [InlineData("gone", "404")]
    public async Task Package_must_match_its_entry(string what, string reason)
    {
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64
            ? "amd64" : "arm64";
        var zip = Zip(what == "id" ? "bilder" : "wetter", what == "version" ? "1.2.0" : "1.0.0");
        // Der Eintrag verspricht einen Vertrag, den der Kern kennt.
        if (what == "contract")
            zip = TestPackages.Zip(_zips, "wetter", manifest: json => json["contract"] = "1.7");
        if (what == "no-zip")
            await File.WriteAllTextAsync(zip = Path.Combine(_zips, "text.zip"), "kein Archiv", Ct);
        _server.Offer("wetter", "1.0.0", zip, entry =>
        {
            if (what == "sha256")
                entry["sha256"] = new string('a', 64);
            if (what == "larger")
                entry["size"] = (int)entry["size"]! - 1;
            if (what == "smaller")
                entry["size"] = (int)entry["size"]! + 1;
            if (what == "arch")
                entry["arch"] = arch;
        });
        if (what == "gone")
            _server.AnswerPackage = http =>
            {
                http.Response.StatusCode = 404;
                return Task.CompletedTask;
            };
        var (factory, admin) = await Start();
        await admin.LoadCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        var load = await Loaded(admin);
        Assert.Null(load.Package);
        Assert.Contains(reason, load.Error);
        AssertNothingLeft(factory);

        // Der Grund bleibt stehen, bis es der Admin wegräumt oder noch einmal versucht.
        await admin.DropCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        Assert.Null((await Catalog(admin)).Load);
    }

    [Fact]
    public async Task Second_load_replaces_the_first()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        _server.Offer("ping", "1.0.0", Zip("ping", "1.0.0"));
        var (factory, admin) = await Start();
        var first = await Load(admin, "wetter", "1.0.0");
        var second = await Load(admin, "ping", "1.0.0");
        var refused = await Assert.ThrowsAsync<ToolboxException>(
            () => admin.InstallModuleAsync(first, Everyone, Ct));
        Assert.Contains("liegt nicht mehr bereit", refused.Message);
        Assert.Null((await admin.GetModuleOverviewAsync(Ct)).Job);

        await admin.InstallModuleAsync(second, Everyone, Ct);
        await Finished(admin);
        AssertNothingLeft(factory);
    }

    [Fact]
    public async Task Load_can_be_cancelled_and_repeated()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, admin) = await Start();
        var aborted = new TaskCompletionSource();
        _server.AnswerPackage = async http =>
        {
            await http.Response.Body.WriteAsync(new byte[100], Ct);
            await http.Response.Body.FlushAsync(Ct);
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => aborted.SetResult(), TaskScheduler.Default);
        };
        await admin.LoadCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        CatalogLoad? load = null;
        for (var i = 0; i < 500 && load is not { Received: 100 }; i++)
        {
            load = (await Catalog(admin)).Load;
            await Task.Delay(10, Ct);
        }
        Assert.Equal((100, null, null), (load!.Received, load.Error, load.Package));
        // Ein zweiter Klick beginnt nicht von vorn.
        await admin.LoadCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        Assert.Equal(1, _server.Requests.Count(request => request.Path.StartsWith("/pakete/")));

        await admin.DropCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Null((await Catalog(admin)).Load);
        AssertNothingLeft(factory);
        // Noch einmal: Es gibt nichts mehr zu verwerfen, und das ist kein Fehler.
        await admin.DropCatalogPackageAsync("wetter", "1.0.0", null, Ct);

        _server.AnswerPackage = null;
        await Load(admin, "wetter", "1.0.0");
    }

    [Fact]
    public async Task Cancelling_leaves_the_package_of_someone_else()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        _server.Offer("ping", "1.0.0", Zip("ping", "1.0.0"));
        var (factory, admin) = await Start();
        await Load(admin, "wetter", "1.0.0");
        var other = await Load(admin, "ping", "1.0.0");

        await admin.DropCatalogPackageAsync("wetter", "1.0.0", null, Ct);
        await admin.DropCatalogPackageAsync("ping", "0.9.0", null, Ct);
        Assert.Equal(other.Content, (await Catalog(admin)).Load!.Package!.Content);
        await admin.DropCatalogPackageAsync("ping", "1.0.0", null, Ct);
        Assert.Null((await Catalog(admin)).Load);
        AssertNothingLeft(factory);

        var client = await factory.CreateSessionClient("anna");
        foreach (var query in (string[])["", "?id=ping", "?version=1.0.0", "?id=ping&version=x"])
            Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/modules/catalog/load" + query, Ct)).StatusCode);
    }

    [Fact]
    public async Task List_that_changes_while_choosing_is_read_once()
    {
        var full = true;
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, _) = await Start();
        var list = $$"""{"format":1,"modules":[{"id":"wetter","name":"W","description":"W","versions":[{"version":"1.0.0","contract":"1.0","url":"{{_server.Address}}","sha256":"{{new string('a', 64)}}","size":1}]}]}""";
        _server.Answer = http => http.Response.WriteAsync((full = !full) ? list : """{"format":1,"modules":[]}""", Ct);
        var views = factory.Services.GetRequiredService<CatalogViews>();
        var source = factory.Services.GetRequiredService<CatalogSources>();
        var changing = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
                await source.RefreshAsync(Ct);
        }, Ct);
        var found = new HashSet<bool>();
        while (!changing.IsCompleted)
            found.Add(views.Find("wetter", "1.0.0", null) is not null);
        await changing;
        Assert.Equal(2, found.Count);
    }

    [Fact]
    public async Task Damaged_catalog_module_is_offered_again_despite_the_image()
    {
        TestPackages.Zip(Image, "probe", "1.0.0", content: "aus dem Image");
        _server.Offer("probe", "1.0.0", Zip("probe", "1.0.0"));
        var (factory, admin) = await Start(packages: ["probe"], source: "catalog", prepare: folder =>
            File.Delete(Directory.GetFiles(folder, "module.json", SearchOption.AllDirectories).Single()));
        await Updated(factory);
        Assert.Equal("1.0.0", Assert.Single((await Catalog(admin)).Offers).Version);
    }

    [Fact]
    public async Task Changed_list_does_not_change_a_shown_package()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, admin) = await Start();
        var package = await Load(admin, "wetter", "1.0.0");
        _server.Clear();
        _server.Offer("wetter", "1.1.0", Zip("wetter", "1.1.0"));
        await admin.RefreshCatalogAsync(Ct);
        Assert.Equal("1.1.0", Assert.Single((await Catalog(admin)).Offers).Version);

        // Neu laden lässt sich die alte nicht mehr, das gezeigte Paket gilt.
        await Assert.ThrowsAsync<ToolboxException>(() => admin.LoadCatalogPackageAsync("wetter", "1.2.0", null, Ct));
        await admin.InstallModuleAsync(package, Everyone, Ct);
        await Finished(admin);
        Assert.Equal("1.0.0", State(factory, "wetter").Current!.Version);
        await Assert.ThrowsAsync<ToolboxException>(() => admin.LoadCatalogPackageAsync("wetter", "1.0.0", null, Ct));
    }

    [Fact]
    public async Task Unused_package_expires()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, admin) = await Start();
        var package = await Load(admin, "wetter", "1.0.0");
        factory.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Null((await Catalog(admin)).Load);
        AssertNothingLeft(factory);
        await Assert.ThrowsAsync<ToolboxException>(() => admin.InstallModuleAsync(package, Everyone, Ct));
    }

    [Fact]
    public async Task Same_version_in_the_image_wins()
    {
        // Mit Recht, damit es sich nicht von selbst installiert.
        TestPackages.Zip(Image, "wetter", "1.1.0", manifest: json => json["rights"] = new JsonArray("network"));
        _server.Offer("wetter", "1.1.0", Zip("wetter", "1.1.0"));
        // Im Kern fest eingebaut: Dafür gibt es kein Paket.
        _server.Offer("good", "9.0.0", Zip("good", "9.0.0"));
        var (_, admin) = await Start();
        for (var i = 0; i < 500 && (await admin.GetModuleOverviewAsync(Ct)).Installable.Count == 0; i++)
            await Task.Delay(10, Ct);
        Assert.Empty((await Catalog(admin)).Offers);

        _server.Offer("wetter", "1.2.0", Zip("wetter", "1.2.0"));
        await admin.RefreshCatalogAsync(Ct);
        Assert.Equal("1.2.0", Assert.Single((await Catalog(admin)).Offers).Version);
    }

    [Fact]
    public async Task Newer_image_takes_over_but_never_swaps_the_same_version()
    {
        TestPackages.Zip(Image, "probe", "1.0.0", content: "aus dem Image");
        var (factory, _) = await Start(packages: ["probe"], source: "catalog");
        await Updated(factory);
        Assert.Null(factory.Services.GetRequiredService<ModuleInstaller>().Job);

        TestPackages.Zip(Image, "probe", "1.1.0");
        var (next, _) = await Start(packages: ["probe"], source: "catalog");
        await Updated(next);
        Assert.Equal(("1.1.0", Host.Packages.PackageSource.Image),
            (State(next, "probe").Current!.Version, State(next, "probe").Current!.Source));
    }

    [Fact]
    public async Task Version_for_a_newer_contract_is_explained()
    {
        _server.Offer("probe", "1.1.0", Zip("probe", "1.1.0"), entry => entry["contract"] = "1.7");
        _server.Offer("wetter", "2.0.0", Zip("wetter", "2.0.0"), entry => entry["contract"] = "2.0");
        var (_, admin) = await Start(packages: ["probe"]);
        var offers = (await Catalog(admin)).Offers;
        Assert.Equal([("probe", null, "1.0.0", "1.1.0 braucht Vertrag 1.7"), ("wetter", null, null, "2.0.0 braucht Vertrag 2.0")],
            offers.Select(offer => (offer.Id, offer.Version, offer.Installed, offer.Note)));
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
        await Assert.ThrowsAsync<ToolboxException>(() => admin.LoadCatalogPackageAsync("probe", "1.1.0", null, Ct));
    }

    [Fact]
    public async Task Without_landlock_it_runs_like_from_the_image()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        var (factory, admin) = await Start();
        Assert.False(factory.Services.GetRequiredService<ModuleStorage>().Protection.Files);
        var package = await Load(admin, "wetter", "1.0.0");
        Assert.Null(package.Error);
        await admin.InstallModuleAsync(package, Everyone, Ct);
        await Finished(admin);
        Assert.True((await admin.GetModuleOverviewAsync(Ct)).Modules.Single(module => module.Id == "wetter").Active);
    }

    [Fact]
    public async Task Failure_and_time_reach_the_page()
    {
        _server.Offer("wetter", "1.0.0", Zip("wetter", "1.0.0"));
        _server.Offer("kaputt", "1.0.0", Zip("kaputt", "1.0.0"), entry => entry["size"] = 0);
        var (factory, admin) = await Start();
        var before = await Catalog(admin);
        Assert.Equal(factory.Clock.GetUtcNow(), before.Sources[0].FetchedAt);
        Assert.Contains("kaputt", Assert.Single(before.Sources[0].Problems));

        _server.Answer = http =>
        {
            http.Response.StatusCode = 503;
            return Task.CompletedTask;
        };
        await admin.RefreshCatalogAsync(Ct);
        var after = await Catalog(admin);
        Assert.Contains("503", after.Sources[0].Error);
        Assert.Equal(before.Sources[0].FetchedAt, after.Sources[0].FetchedAt);
        Assert.Single(after.Offers);
    }

    [Fact]
    public async Task Only_admins_reach_the_catalog()
    {
        _server.Offer("probe", "1.1.0", Zip("probe", "1.1.0"));
        var (factory, admin) = await Start(packages: ["probe"]);
        Assert.Equal(1, (await admin.GetMeAsync(Ct)).Updates);
        var asked = _server.ListRequests;
        foreach (var client in (HttpClient[])[await factory.CreateSessionClient("berta"), await factory.CreateTokenClient("anna", "probe")])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/modules/catalog/refresh", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
                "/api/modules/catalog/load", new { id = "probe", version = "1.1.0" }, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/modules/catalog/load?id=probe&version=1.1.0", Ct)).StatusCode);
            Assert.Equal(0, (await new ToolboxClient(client).GetMeAsync(Ct)).Updates);
        }
        Assert.Equal(asked, _server.ListRequests);
    }

    [Fact]
    public async Task Switched_off_there_is_no_catalog()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"] };
        var admin = new ToolboxClient(await factory.CreateAdminClient("anna"));
        var view = await Catalog(admin);
        Assert.Empty(view.Sources);
        Assert.Empty(view.Offers);
        Assert.False(view.AllowCommunity);
        await Assert.ThrowsAsync<ToolboxException>(() => admin.LoadCatalogPackageAsync("probe", "1.1.0", null, Ct));
        await admin.RefreshCatalogAsync(Ct);
    }

    private async Task<(ToolboxFactory Factory, ToolboxClient Admin)> Start(
        string[]? packages = null, string source = "image", Action<string>? prepare = null)
    {
        var factory = new ToolboxFactory
        {
            Settings = { ["Modules:Packages"] = Image },
        };
        _factories.Add(factory);
        foreach (var id in packages ?? [])
            TestPackages.Install(factory.ModulesDirectory, id, source, json => json.Remove("cleanupHours"));
        prepare?.Invoke(factory.ModulesDirectory);
        factory.ReplaceServices = services => services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System));
        _server.Use(factory);
        var admin = new ToolboxClient(await factory.CreateAdminClient("anna"));
        await admin.RefreshCatalogAsync(Ct);
        Assert.Null(Assert.Single((await Catalog(admin)).Sources).Error);
        return (factory, admin);
    }

    private string Zip(string id, string version) => TestPackages.Zip(_zips, id, version);

    private static PackageState State(ToolboxFactory factory, string id)
        => PackageState.Read(Path.Combine(factory.ModulesDirectory, id))!;

    private static async Task<CatalogView> Catalog(ToolboxClient admin) => (await admin.GetModuleOverviewAsync(Ct)).Catalog;

    private static async Task<PackagePreview> Load(ToolboxClient admin, string id, string version)
    {
        await admin.LoadCatalogPackageAsync(id, version, null, Ct);
        var load = await Loaded(admin);
        Assert.Null(load.Error);
        Assert.Equal((id, version), (load.Id, load.Version));
        return load.Package!;
    }

    private static async Task<CatalogLoad> Loaded(ToolboxClient admin)
    {
        for (var i = 0; i < 1000; i++)
        {
            if ((await Catalog(admin)).Load is { } load && (load.Error ?? (object?)load.Package) is not null)
                return load;
            await Task.Delay(10, Ct);
        }
        throw new TimeoutException("Das Paket kommt nicht an.");
    }

    private static async Task Finished(ToolboxClient admin)
    {
        for (var i = 0; i < 1500; i++)
        {
            if ((await admin.GetModuleOverviewAsync(Ct)).Job is { Done: true } job)
            {
                Assert.Null(job.Error);
                return;
            }
            await Task.Delay(20, Ct);
        }
        throw new TimeoutException("Der Auftrag wird nicht fertig.");
    }

    private static Task Updated(ToolboxFactory factory)
        => factory.Services.GetRequiredService<ImageUpdates>().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

    /// <summary>Gelöscht wird im Hintergrund, kurz nach der Antwort.</summary>
    private static void AssertNothingLeft(ToolboxFactory factory)
    {
        var staging = Path.Combine(factory.ModulesDirectory, ".neu");
        Assert.True(SpinWait.SpinUntil(
            () => !Directory.Exists(staging) || Directory.GetFileSystemEntries(staging).Length == 0, TimeSpan.FromSeconds(10)));
    }
}
