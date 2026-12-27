using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Welche Herkunft welche ersetzen darf und wessen Daten ein neues Modul bekommt.</summary>
public sealed class PackageOriginTests : IAsyncLifetime
{
    private const string A = "https://github.com/berta/toolbox-wetter";
    private const string B = "https://git.example.com/carl/wetter";
    private const string Reserved = "gehört zur Toolbox";
    private const string Other = "Schon aus einer anderen Quelle installiert. Entferne das Modul zuerst.";

    private static readonly ModuleRules Everyone = new(true, true, [], []);
    private static readonly JobOwner Anna = new("anna");

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory;

    public PackageOriginTests() => _factory = new ToolboxFactory
    {
        Settings = { ["Modules:Packages"] = Image, ["Modules:AllowUnprotected"] = "true" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Image => Path.Combine(_zips, "image");

    private string Folder => Path.Combine(_factory.ModulesDirectory, "neu");

    private ModuleInstaller Installer => _factory.Services.GetRequiredService<ModuleInstaller>();

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Image);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
        return ValueTask.CompletedTask;
    }

    /// <param name="installed">null: nichts.</param>
    /// <param name="reserved">Ob die ID im Image vorkommt.</param>
    /// <param name="refusal">null: erlaubt.</param>
    [Theory]
    [InlineData(null, "image", false, null)]
    [InlineData(null, "catalog", false, null)]
    [InlineData(null, "upload", false, null)]
    [InlineData(null, A, false, null)]
    [InlineData(null, "catalog", true, null)]
    [InlineData(null, "upload", true, null)]
    [InlineData(null, A, true, Reserved)]
    [InlineData("image", "catalog", true, null)]
    [InlineData("catalog", "image", true, null)]
    [InlineData("image", "upload", true, null)]
    [InlineData("image", A, true, Reserved)]
    [InlineData("catalog", A, false, Other)]
    [InlineData("upload", "image", false, null)]
    [InlineData("upload", "catalog", false, null)]
    [InlineData("upload", "upload", false, null)]
    [InlineData("upload", A, false, Other)]
    [InlineData("upload", A, true, Reserved)]
    [InlineData(A, "image", true, Other)]
    [InlineData(A, "catalog", false, Other)]
    [InlineData(A, "upload", false, null)]
    [InlineData(A, A, false, null)]
    [InlineData(A, A, true, null)]
    [InlineData(A, B, false, Other)]
    [InlineData(A, B, true, Reserved)]
    public async Task Only_the_right_origin_may_replace(string? installed, string package, bool reserved, string? refusal)
    {
        if (installed is not null && refusal != Reserved)
            Assert.Equal(refusal is null, Origin(package).MayReplace(Origin(installed)));
        if (reserved)
            Reserve();
        await Start();
        if (installed is not null)
        {
            // So, wie es stünde, wenn die ID erst danach in Image oder Katalog kam.
            await Installer.Install(await Prepare("1.0.0", "image"), Everyone, Anna);
            Assert.Null(Installer.Job!.Error);
            var state = PackageState.Read(Folder)!;
            Set(state with { Current = state.Current! with { Source = Origin(installed).Source, Address = Origin(installed).Address } });
        }

        var next = await Prepare("1.1.0", package);
        Task Begin() => installed is null ? Installer.Install(next, Everyone, Anna) : Installer.Update(next, Anna);
        if (refusal is null)
        {
            await Begin();
            Assert.Null(Installer.Job!.Error);
            Assert.Equal(Origin(package), PackageState.Read(Folder)!.Current!.Origin);
            return;
        }
        var before = Installer.Job;
        Assert.Contains(refusal, Assert.Throws<RejectedException>(() => { _ = Begin(); }).Message);
        Assert.Contains(refusal, Installer.FindRefusal(next.Manifest, next.Origin, next.Content)!.ToString());
        Assert.Same(before, Installer.Job);
    }

    [Fact]
    public async Task Id_in_the_image_is_reserved_before_the_packages_are_loaded()
    {
        Reserve();
        await Start();
        var store = new PackageStore(_factory.Services.GetRequiredService<ModuleStorage>(), Image, _factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PackageStore>>());
        Assert.Empty(store.Image);
        var ids = new ReservedIds(store, _factory.Services.GetRequiredService<CatalogSources>());
        Assert.True(ids.Contains("neu"));
        Assert.False(ids.Contains("wetter"));
    }

    [Fact]
    public async Task Id_in_the_last_list_is_reserved_without_a_connection()
    {
        await using var server = await FakeCatalog.StartAsync();
        server.Use(_factory);
        _factory.ReplaceServices = services => services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System));
        server.Offer("neu", "3.0.0", TestPackages.Zip(_zips, "neu", "3.0.0"), entry => entry["contract"] = "9.0");
        await Start();
        await _factory.Services.GetRequiredService<CatalogSources>().RefreshAsync(Ct);
        server.Answer = http =>
        {
            http.Response.StatusCode = 503;
            return Task.CompletedTask;
        };
        await _factory.Services.GetRequiredService<CatalogSources>().RefreshAsync(Ct);
        var package = await Prepare("1.0.0", A);
        Assert.Contains(Reserved, Assert.Throws<RejectedException>(() => { _ = Installer.Install(package, Everyone, Anna); }).Message);
    }

    [Theory]
    [InlineData("image", A)]
    [InlineData("catalog", A)]
    [InlineData("upload", A)]
    [InlineData(B, A)]
    [InlineData(null, A)]
    [InlineData(A, "image")]
    [InlineData(A, "upload")]
    [InlineData("image", "upload")]
    [InlineData(null, "image")]
    public async Task Data_of_another_origin_must_be_confirmed(string? from, string package)
    {
        await Leave(from);
        var next = await Prepare("1.1.0", package);
        var taken = new TakenData(from is null ? null : Origin(from));
        Assert.Equal(taken, Installer.FindTaken("neu", next.Origin));

        foreach (var wrong in (TakenData?[])[null, new TakenData(new PackageOrigin(PackageSource.Community, "https://example.com/x/y"))])
            Assert.Contains("Inzwischen liegen andere Daten da",
                Assert.Throws<RejectedException>(() => { _ = Installer.Install(next, Everyone, Anna, wrong); }).Message);
        await Installer.Install(next, Everyone, Anna, taken);
        Assert.Null(Installer.Job!.Error);
        Assert.Equal("bleibt", await File.ReadAllTextAsync(Path.Combine(Folder, "data", "notiz.txt"), Ct));
        Assert.Null(PackageState.Read(Folder)!.RemovedFrom);
    }

    [Theory]
    [InlineData("image", "catalog")]
    [InlineData("upload", "upload")]
    [InlineData(A, A)]
    public async Task Same_origin_needs_no_confirmation(string from, string package)
    {
        await Leave(from);
        var next = await Prepare("1.1.0", package);
        Assert.Null(Installer.FindTaken("neu", next.Origin));
        // Bestätigt, was es nicht gibt: Dann hat sich etwas geändert.
        Assert.Throws<RejectedException>(() => { _ = Installer.Install(next, Everyone, Anna, new TakenData(null)); });
        await Installer.Install(next, Everyone, Anna);
        Assert.Null(Installer.Job!.Error);
        Assert.True(File.Exists(Path.Combine(Folder, "data", "notiz.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleted_data_leaves_nothing_to_confirm(bool atOnce)
    {
        await Leave("image", deleteData: atOnce);
        if (!atOnce)
            await Installer.DeleteData("neu", Anna);
        Assert.Equal(new PackageState(null, null, null, true, null), PackageState.Read(Folder));
        var next = await Prepare("1.1.0", A);
        Assert.Null(Installer.FindTaken("neu", next.Origin));
        await Installer.Install(next, Everyone, Anna);
        Assert.Null(Installer.Job!.Error);
        Assert.False(File.Exists(Path.Combine(Folder, "data", "notiz.txt")));
    }

    [Fact]
    public async Task Interrupted_install_over_old_data_still_names_their_origin()
    {
        await Leave("image");
        Installer.AfterStep = step =>
        {
            if (step == "pending")
                throw new InvalidOperationException("Strom weg");
        };
        await Installer.Install(await Prepare("1.1.0", A), Everyone, Anna, new TakenData(Origin("image")));
        Assert.NotNull(Installer.Job!.Error);
        Assert.Equal(Origin("image"), PackageState.Read(Folder)!.RemovedFrom);
        Assert.Equal(new TakenData(Origin("image")), Installer.FindTaken("neu", Origin(A)));
    }

    [Fact]
    public async Task Going_back_after_an_upload_restores_the_origin()
    {
        await Start();
        await Installer.Install(await Prepare("1.0.0", A), Everyone, Anna);
        await Installer.Update(await Prepare("1.1.0", "upload"), Anna);
        Assert.Null(Installer.Job!.Error);
        await Installer.GoBack("neu", Anna);
        Assert.Null(Installer.Job!.Error);
        Assert.Equal(Origin(A), PackageState.Read(Folder)!.Current!.Origin);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Community_needs_isolation_like_an_upload(bool allowed)
    {
        _factory.Settings["Modules:AllowUnprotected"] = allowed.ToString();
        await Start();
        var package = await Prepare("1.0.0", A);
        var refusal = Installer.FindRefusal(package.Manifest, package.Origin, package.Content);
        Assert.Equal(allowed, refusal is null);
        if (!allowed)
            Assert.Contains("Modules__AllowUnprotected=true", refusal!.ToString());
    }

    /// <summary>Etwas, das sich nicht von selbst installiert.</summary>
    private void Reserve() => TestPackages.Zip(Image, "neu", "0.1.0", manifest: json => json["rights"] = new JsonArray("network"));

    private Task Start() => _factory.CreateSessionClient("anna");

    /// <summary>Installiert, legt Daten an und entfernt es wieder.</summary>
    /// <param name="from">null: entfernt, bevor sich der Kern die Herkunft merkte.</param>
    private async Task Leave(string? from, bool deleteData = false)
    {
        await Start();
        await Installer.Install(await Prepare("1.0.0", from ?? "image"), Everyone, Anna);
        await File.WriteAllTextAsync(Path.Combine(Folder, "data", "notiz.txt"), "bleibt", Ct);
        await Installer.Remove("neu", deleteData, Anna);
        Assert.Null(Installer.Job!.Error);
        if (deleteData)
            return;
        Assert.Equal(Origin(from ?? "image"), PackageState.Read(Folder)!.RemovedFrom);
        if (from is null)
            await File.WriteAllTextAsync(Path.Combine(Folder, PackageState.FileName), """{"removed":true}""", Ct);
    }

    private void Set(PackageState state)
    {
        state.Write(Folder);
        _factory.Services.GetRequiredService<ModuleIntroducer>().Show(
            InstalledModules.Read(_factory.Services.GetRequiredService<ModuleStorage>(), "neu"), null);
    }

    private Task<PreparedPackage> Prepare(string version, string origin)
        => _factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_zips, "neu", version), Origin(origin), NetworkReach.Internet, Ct);

    private static PackageOrigin Origin(string text) => text switch
    {
        "image" => PackageOrigin.Image,
        "catalog" => PackageOrigin.Catalog,
        "upload" => PackageOrigin.Upload,
        _ => new PackageOrigin(PackageSource.Community, text),
    };
}
