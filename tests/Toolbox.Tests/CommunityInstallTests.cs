using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Host.Processes;
using PackageState = Toolbox.Host.Packages.PackageState;

namespace Toolbox.Tests;

/// <summary>Module aus fremden Repositories, vom Eintragen bis zum Update, über dieselbe API wie die Seite.</summary>
public sealed class CommunityInstallTests : IAsyncLifetime
{
    private const string Berta = "berta/wetter";
    private const string Carl = "carl/wetter";

    private static readonly ModuleRules Everyone = new(true, true, [], []);

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly List<ToolboxFactory> _factories = [];
    private FakeCatalog _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Image => Path.Combine(_zips, "image");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Image);
        _server = await FakeCatalog.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _factories.ForEach(factory => factory.Dispose());
        await _server.DisposeAsync();
        Directory.Delete(_zips, recursive: true);
    }

    [Fact]
    public async Task Module_from_an_address_is_installed_and_updated()
    {
        var snippets = PackageModules.Zip(Path.Combine(_zips, "eins"), "snippets", "1.0.0");
        _server.Offer("snippets", "1.0.0", snippets, repository: Berta);
        var (factory, admin) = await Start();
        var address = _server.Repository(Berta);

        var source = await admin.AddSourceAsync(address, Ct);
        Assert.Equal((address, address["https://".Length..], true, null), (source.Address, source.Title, source.Home, source.Error));
        Assert.Equal(["snippets"], source.Offers);
        var view = await Catalog(admin);
        Assert.Equal([null, address], view.Sources.Select(known => known.Address));
        Assert.Equal((address, "1.0.0", null, null), Assert.Single(view.Offers) is var offer
            ? (offer.Address, offer.Version, offer.Installed, offer.Note) : default);
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);

        var package = await Load(admin, "snippets", "1.0.0", address);
        Assert.Equal((PackageSource.Community, address, null), (package.Source, package.Address, package.TakesOver));
        await admin.InstallModuleAsync(package, Everyone, Ct);
        await Finished(admin);
        Assert.Empty((await Catalog(admin)).Offers);
        var berta = await factory.CreateSessionClient("berta");
        (await berta.PostAsync("/api/snippets", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();

        _server.Offer("snippets", "1.1.0", PackageModules.Zip(Path.Combine(_zips, "zwei"), "snippets", "1.1.0"), repository: Berta);
        await admin.RefreshCatalogAsync(Ct);
        Assert.Equal(1, (await admin.GetMeAsync(Ct)).Updates);
        Assert.Equal("1.0.0", Assert.Single((await Catalog(admin)).Offers).Installed);
        await admin.UpdateModuleAsync(await Load(admin, "snippets", "1.1.0", address), Ct);
        await Finished(admin);
        Assert.Contains("bleibt", await berta.GetStringAsync("/api/snippets", Ct));
        Assert.Equal(new(Host.Packages.PackageSource.Community, address), State(factory, "snippets").Current!.Origin);
        Assert.Equal((address, true), (await Installed(admin, "snippets")) is var module ? (module.Address, module.HasUpdates) : default);
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
    }

    [Fact]
    public async Task Same_free_id_from_two_addresses_stays_apart()
    {
        Offer("wetter", "1.0.0", Berta);
        Offer("wetter", "2.0.0", Carl);
        var (factory, admin) = await Start(Berta, Carl);
        Assert.Equal([(_server.Repository(Berta), "1.0.0"), (_server.Repository(Carl), "2.0.0")],
            (await Catalog(admin)).Offers.Select(offer => (offer.Address!, offer.Version!)));
        await Refused(NotOffered, () => admin.LoadCatalogPackageAsync("wetter", "2.0.0", _server.Repository(Berta), Ct));

        await Install(admin, "wetter", "1.0.0", Berta);

        Assert.Equal(_server.Repository(Berta), State(factory, "wetter").Current!.Address);
        // Die zweite steht noch da, mit dem Grund.
        var other = Assert.Single((await Catalog(admin)).Offers);
        Assert.Equal((_server.Repository(Carl), null, null, "Schon aus einer anderen Quelle installiert. Entferne das Modul zuerst."),
            (other.Address, other.Version, other.Installed, other.Note));
    }

    [Fact]
    public async Task Second_source_cannot_slip_in_an_update()
    {
        Offer("wetter", "1.0.0", Berta);
        Offer("wetter", "9.0.0", Carl);
        var (factory, admin) = await Start(Berta, Carl);
        // Vorher angesehen, danach kam das von Berta dazu.
        var sneaked = await Load(admin, "wetter", "9.0.0", _server.Repository(Carl));
        await Install(admin, "wetter", "1.0.0", Berta);

        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
        await Refused(NotOffered, () => admin.LoadCatalogPackageAsync("wetter", "9.0.0", _server.Repository(Carl), Ct));
        await Refused(NotReady, () => admin.UpdateModuleAsync(sneaked, Ct));
        Assert.Equal("1.0.0", State(factory, "wetter").Current!.Version);
    }

    [Fact]
    public async Task Reserved_id_is_explained()
    {
        Offer("snippets", "1.0.0");
        TestPackages.Zip(Image, "ping", manifest: json => json["rights"] = new System.Text.Json.Nodes.JsonArray("network"));
        Offer("ping", "9.0.0", Berta);
        Offer("snippets", "9.0.0", Berta);
        var (_, admin) = await Start(Berta);
        foreach (var id in (string[])["ping", "snippets"])
        {
            var offer = (await Catalog(admin)).Offers.Single(offer => offer.Id == id && offer.Address is not null);
            Assert.Equal((null, $"Die ID „{id}“ gehört zur Toolbox."), (offer.Version, offer.Note));
            await Refused(NotOffered, () => admin.LoadCatalogPackageAsync(id, "9.0.0", offer.Address, Ct));
        }
    }

    [Fact]
    public async Task Removed_address_keeps_the_module_running_without_updates()
    {
        Offer("wetter", "1.0.0", Berta);
        var (factory, admin) = await Start(Berta);
        await Install(admin, "wetter", "1.0.0", Berta);
        Offer("wetter", "1.1.0", Berta);
        await admin.RefreshCatalogAsync(Ct);
        Assert.Equal(1, (await admin.GetMeAsync(Ct)).Updates);

        await admin.RemoveSourceAsync(_server.Repository(Berta), Ct);

        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
        Assert.Empty((await Catalog(admin)).Offers);
        Assert.False((await Installed(admin, "wetter")).HasUpdates);
        Assert.Equal("1.0.0", await (await factory.CreateSessionClient("berta")).GetStringAsync("/api/wetter/version", Ct));

        // Eintragen bringt die Updates zurück.
        await admin.AddSourceAsync(_server.Repository(Berta), Ct);
        Assert.True((await Installed(admin, "wetter")).HasUpdates);
        Assert.Equal(1, (await admin.GetMeAsync(Ct)).Updates);
        await admin.UpdateModuleAsync(await Load(admin, "wetter", "1.1.0", _server.Repository(Berta)), Ct);
        await Finished(admin);
        Assert.Equal("1.1.0", State(factory, "wetter").Current!.Version);
    }

    [Fact]
    public async Task Package_from_a_removed_address_cannot_be_confirmed()
    {
        Offer("wetter", "1.0.0", Berta);
        var (factory, admin) = await Start(Berta);
        var package = await Load(admin, "wetter", "1.0.0", _server.Repository(Berta));

        await admin.RemoveSourceAsync(_server.Repository(Berta), Ct);

        Assert.Null((await Catalog(admin)).Load);
        await Refused(NotReady, () => admin.InstallModuleAsync(package, Everyone, Ct));
        Assert.False(File.Exists(Path.Combine(factory.ModulesDirectory, "wetter", "state.json")));
    }

    [Fact]
    public async Task Address_can_be_removed_while_its_package_loads()
    {
        Offer("wetter", "1.0.0", Berta);
        var (factory, admin) = await Start(Berta);
        var aborted = new TaskCompletionSource();
        _server.AnswerPackage = async http =>
        {
            await http.Response.Body.WriteAsync(new byte[10], Ct);
            await http.Response.Body.FlushAsync(Ct);
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => aborted.SetResult(), TaskScheduler.Default);
        };
        await admin.LoadCatalogPackageAsync("wetter", "1.0.0", _server.Repository(Berta), Ct);
        for (var i = 0; i < 500 && (await Catalog(admin)).Load is not { Received: > 0 }; i++)
            await Task.Delay(10, Ct);

        await admin.RemoveSourceAsync(_server.Repository(Berta), Ct);

        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Null((await Catalog(admin)).Load);
        var staging = Path.Combine(factory.ModulesDirectory, ".neu");
        Assert.True(SpinWait.SpinUntil(
            () => !Directory.Exists(staging) || Directory.GetFileSystemEntries(staging).Length == 0, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Identical_content_keeps_the_confirmed_origin()
    {
        var zip = TestPackages.Zip(_zips, "wetter", "1.0.0");
        _server.Offer("wetter", "1.0.0", zip, repository: Berta);
        _server.Offer("wetter", "1.0.0", zip, repository: Carl);
        var (factory, admin) = await Start(Berta, Carl);
        var seen = await Load(admin, "wetter", "1.0.0", _server.Repository(Berta));
        // Ein anderer Admin sieht sich dasselbe Paket von Carl an.
        var other = await Load(admin, "wetter", "1.0.0", _server.Repository(Carl));
        Assert.Equal(seen.Content, other.Content);

        await Refused(NotReady, () => admin.InstallModuleAsync(seen, Everyone, Ct));
        await admin.InstallModuleAsync(other, Everyone, Ct);
        await Finished(admin);
        Assert.Equal(_server.Repository(Carl), State(factory, "wetter").Current!.Address);
    }

    [Fact]
    public async Task Data_of_someone_else_is_shown_and_confirmed()
    {
        Offer("wetter", "1.0.0", Berta);
        Offer("wetter", "1.0.0", Carl);
        var (factory, admin) = await Start(Berta, Carl);
        await Install(admin, "wetter", "1.0.0", Berta);
        await admin.RemoveModuleAsync("wetter", deleteData: false, Ct);
        await Finished(admin);

        // Dieselbe Adresse bekommt ihre Daten ohne Frage wieder.
        Assert.Null((await Load(admin, "wetter", "1.0.0", _server.Repository(Berta))).TakesOver);
        var package = await Load(admin, "wetter", "1.0.0", _server.Repository(Carl));
        Assert.Equal(new TakenData(new(PackageSource.Community, _server.Repository(Berta))), package.TakesOver);
        await Refused("Inzwischen liegen andere Daten da", () => admin.InstallModuleAsync(package with { TakesOver = null }, Everyone, Ct));
        await admin.InstallModuleAsync(package, Everyone, Ct);
        await Finished(admin);
        Assert.Equal(_server.Repository(Carl), State(factory, "wetter").Current!.Address);
    }

    [Fact]
    public async Task Switched_off_sources_are_listed_but_not_used()
    {
        Offer("wetter", "1.0.0", Berta);
        var (first, before) = await Start(Berta);
        await Install(before, "wetter", "1.0.0", Berta);
        Offer("wetter", "1.1.0", Berta);

        using var factory = new ToolboxFactory(dataDirectory: first.DataDirectory)
        {
            ModulesDirectory = first.ModulesDirectory, Settings = { ["Modules:AllowUnprotected"] = "true" },
        };
        var admin = new ToolboxClient(await factory.CreateSessionClient("anna"));
        var asked = _server.RequestsOf(Berta);
        await admin.RefreshCatalogAsync(Ct);
        var view = await Catalog(admin);
        Assert.False(view.AllowCommunity);
        Assert.Equal(_server.Repository(Berta), Assert.Single(view.Sources).Address);
        Assert.Empty(view.Offers);
        Assert.False((await Installed(admin, "wetter")).HasUpdates);
        Assert.Equal(0, (await admin.GetMeAsync(Ct)).Updates);
        Assert.Equal(asked, _server.RequestsOf(Berta));
        await Refused("Modules__AllowCommunity=true", () => admin.AddSourceAsync(_server.Repository(Carl), Ct));
        await Refused(NotOffered, () => admin.LoadCatalogPackageAsync("wetter", "1.1.0", _server.Repository(Berta), Ct));
        await admin.RemoveSourceAsync(_server.Repository(Berta), Ct);
        Assert.Empty((await Catalog(admin)).Sources);
    }

    /// <summary>Ein Repository sucht sich seine ID selbst aus. Keine darf mit einer Adresse der Verwaltung zusammenfallen.</summary>
    [Theory]
    [InlineData("sources")]
    [InlineData("catalog")]
    [InlineData("uploads")]
    [InlineData("admin")]
    [InlineData("setup")]
    public async Task Module_named_like_a_route_can_be_managed(string id)
    {
        Offer(id, "1.0.0", Berta);
        Offer(id, "1.1.0", Berta);
        var (factory, admin) = await Start(Berta);
        var address = _server.Repository(Berta);
        await Install(admin, id, "1.1.0", Berta);
        await admin.SetModuleRulesAsync(id, Everyone with { Enabled = false }, Ct);
        await admin.GetModuleOutputAsync(id, Ct);
        await admin.RemoveModuleAsync(id, deleteData: false, Ct);
        await Finished(admin);
        Assert.True(State(factory, id).Removed);
        await admin.DeleteModuleDataAsync(id, Ct);
        Assert.Empty((await admin.GetModuleOverviewAsync(Ct)).Leftovers);
        Assert.Equal(address, (await Catalog(admin)).Sources[^1].Address);
    }

    [Fact]
    public async Task Answers_of_the_source_routes()
    {
        var (factory, admin) = await Start();
        var client = await factory.CreateSessionClient("anna");
        foreach (var address in (string?[])[null, "", "http://example.com/x", "https://berta:geheim@example.com/x", new string('x', 5000)])
        {
            var answer = await client.PostAsJsonAsync("/api/modules/catalog/sources", new { address }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.DoesNotContain("geheim", await answer.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync("/api/modules/catalog/sources/remove", new { address = "https://example.com/x" }, Ct)).StatusCode);
        Assert.Single((await Catalog(admin)).Sources);
    }

    private void Offer(string id, string version, string? repository = null)
        => _server.Offer(id, version, TestPackages.Zip(
            Directory.CreateDirectory(Path.Combine(_zips, repository?.Replace('/', '-') ?? "katalog")).FullName, id, version,
            manifest: json => json["description"] = repository ?? "Katalog"), repository: repository);

    private async Task<(ToolboxFactory Factory, ToolboxClient Admin)> Start(params string[] repositories)
    {
        var factory = new ToolboxFactory
        {
            Settings = { ["Modules:Packages"] = Image, ["Modules:AllowCommunity"] = "true", ["Modules:AllowUnprotected"] = "true" },
            ReplaceServices = services => services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System)),
        };
        _factories.Add(factory);
        _server.Use(factory);
        var admin = new ToolboxClient(await factory.CreateAdminClient("anna"));
        await admin.RefreshCatalogAsync(Ct);
        foreach (var repository in repositories)
            await admin.AddSourceAsync(_server.Repository(repository), Ct);
        return (factory, admin);
    }

    private async Task Install(ToolboxClient admin, string id, string version, string repository)
    {
        await admin.InstallModuleAsync(await Load(admin, id, version, _server.Repository(repository)), Everyone, Ct);
        await Finished(admin);
    }

    private static PackageState State(ToolboxFactory factory, string id)
        => PackageState.Read(Path.Combine(factory.ModulesDirectory, id))!;

    private static async Task<CatalogView> Catalog(ToolboxClient admin) => (await admin.GetModuleOverviewAsync(Ct)).Catalog;

    private static async Task<InstalledPackage> Installed(ToolboxClient admin, string id)
        => (await admin.GetModuleOverviewAsync(Ct)).Modules.Single(module => module.Id == id).Package!;

    private const string NotOffered = "gibt es dort nicht mehr";
    private const string NotReady = "liegt nicht mehr bereit";

    private static async Task Refused(string reason, Func<Task> action)
        => Assert.Contains(reason, (await Assert.ThrowsAsync<ToolboxException>(action)).Message);

    private static async Task<PackagePreview> Load(ToolboxClient admin, string id, string version, string address)
    {
        await admin.LoadCatalogPackageAsync(id, version, address, Ct);
        for (var i = 0; i < 1000; i++)
        {
            if ((await Catalog(admin)).Load is { } load && (load.Error ?? (object?)load.Package) is not null)
            {
                Assert.Equal((null, id, address), (load.Error, load.Id, load.Address));
                return load.Package!;
            }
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
}
