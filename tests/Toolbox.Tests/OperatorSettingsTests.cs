using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.Texts;

namespace Toolbox.Tests;

/// <summary>Zahlen, die der Betreiber für ein Modul festlegt: gelesen, geprüft und bis ins Modul gereicht.</summary>
public sealed class OperatorSettingsTests : IDisposable
{
    private const string Days = "Modules:Settings:probe:days";

    private readonly string _folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(null, 7)]
    [InlineData("-2", -2)]
    [InlineData("0", 0)]
    [InlineData("30", 30)]
    [InlineData("3650", 3650)]
    public void Value_or_default(string? text, long expected)
    {
        var (values, error) = Settings((Days, text)).For(Manifest("probe", ("days", -2, 3650, 7), ("maxSize", 1, 9007199254740991, 5)));
        Assert.Null(error);
        Assert.Equal(new Dictionary<string, long> { ["days"] = expected, ["maxSize"] = 5 }, values);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3651")]
    [InlineData("-7")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1e3")]
    [InlineData("1,000")]
    [InlineData("1.000")]
    [InlineData("7.0")]
    [InlineData(" 7 ")]
    [InlineData("7\n")]
    [InlineData("7\0")]
    [InlineData("0x7")]
    [InlineData("٧")]
    [InlineData("9223372036854775808")]
    [InlineData("-99999999999999999999999")]
    public void Anything_but_a_whole_number_in_range_is_refused(string text)
    {
        var (values, error) = Settings((Days, text)).For(Manifest("probe", ("days", 1, 3650, 7)));
        Assert.Empty(values);
        var shown = text.Replace('\n', '?').Replace('\0', '?');
        Assert.Equal(
            $"The setting \"{Days}\" must be a whole number from 1 to 3650, not \"{shown}\".", error?.In(Languages.English));
    }

    [Fact]
    public void Upper_and_lower_case_do_not_matter()
        => Assert.Equal(9, Settings(("MODULES:SETTINGS:PROBE:DAYS", "9")).For(Manifest("probe", ("days", 1, 10, 7))).Values["days"]);

    [Fact]
    public void A_module_named_like_a_core_section_gets_nothing_from_it()
    {
        var settings = Settings(("Auth:ClientSecret", "424242"), ("Auth:ClientId", "geheim"));
        var manifest = Manifest("auth", ("clientSecret", 1, 1_000_000, 5), ("clientId", 1, 10, 6));
        var (values, error) = settings.For(manifest);
        Assert.Null(error);
        Assert.Equal(new Dictionary<string, long> { ["clientSecret"] = 5, ["clientId"] = 6 }, values);

        (_, error) = Settings(("Auth:ClientSecret", "424242"), ("Modules:Settings:auth:clientSecret", "x")).For(manifest);
        Assert.Contains("\"x\"", error?.In(Languages.English));
        Assert.DoesNotContain("424242", error!.In(Languages.English));
        Assert.Empty(settings.Warnings([manifest]));
    }

    [Fact]
    public void Unknown_entries_name_the_version_but_not_their_value()
    {
        var settings = Settings(
            (Days, "30"), ("Modules:Settings:probe:day", "geheim"), ("Modules:Settings:probe:days:0", "4711"),
            ("Modules:Settings:weg:days", "1"), ("Modules:Settings:other:x", "1"));
        Assert.Equal(
            [
                "Version 1.0.0 of the module \"other\" does not know the setting Modules__Settings__other__x",
                "Version 1.0.0 of the module \"probe\" does not know the setting Modules__Settings__probe__day",
                "Version 1.0.0 of the module \"probe\" does not know the setting Modules__Settings__probe__days__0",
            ],
            settings.Warnings([Manifest("probe", ("days", 1, 3650, 7)), Manifest("other")]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Old_keys_are_named_in_the_log()
    {
        var settings = Settings(
            ("Dateien:Days", "3"), ("Dateien:MaxFileMegabytes", "4"), ("Dateien:MaxUserMegabytes", "5"), ("Dateien:Directory", "/geheim"));
        Assert.Equal(
            [
                "Dateien__Days has no effect anymore, use Modules__Settings__dateien__days instead",
                "Dateien__MaxFileMegabytes has no effect anymore, use Modules__Settings__dateien__maxFileMegabytes instead",
                "Dateien__MaxUserMegabytes has no effect anymore, use Modules__Settings__dateien__maxUserMegabytes instead",
                "Dateien__Directory has no effect anymore, the files are in the data folder of the module",
            ],
            settings.Warnings([Manifest("dateien", ("days", 1, 10, 7), ("maxFileMegabytes", 1, 10, 7), ("maxUserMegabytes", 1, 10, 7))]));
        // Ohne das Modul gibt es nichts, wofür der neue Name gälte.
        Assert.Empty(settings.Warnings([Manifest("probe")]));
        Assert.Empty(Settings().Warnings([Manifest("dateien")]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Module_reads_them_from_config(bool realProcess)
    {
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"], RealProcesses = realProcess, Manifest = json => Declare(json, ("days", 1, 3650, 7), ("maxSize", 1, 10, 5)),
            Settings = { [Days] = "30", ["Modules:Settings:probe:day"] = "geheim" },
        };
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal(
            new Dictionary<string, string> { ["days"] = "30", ["maxSize"] = "5" },
            await client.GetFromJsonAsync<Dictionary<string, string>>("/api/probe/settings", Ct));
        Assert.Single(factory.LogMessages, line => line.Contains("does not know the setting Modules__Settings__probe__day"));
        Assert.DoesNotContain(factory.LogMessages, line => line.Contains("geheim"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_invalid_value_stops_only_this_module(bool knownBefore)
    {
        const string error = "Die Einstellung \"Modules:Settings:probe:days\" muss eine ganze Zahl von 1 bis 3650 sein, nicht \"abc\".";
        if (knownBefore)
            using (var before = Start(null))
                await (await before.CreateSessionClient("anna")).GetStringAsync("/api/probe/ping", Ct);

        using (var factory = Start("abc"))
        {
            var admin = await factory.CreateAdminClient("anna");
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/probe/ping", Ct)).StatusCode);
            Assert.Equal("pong", await admin.GetStringAsync("/api/other/ping", Ct));
            Assert.Equal((false, error), await StateOf(admin, "probe"));
            Assert.Equal((true, null), await StateOf(admin, "other"));
            Assert.Single(factory.LogMessages, line => line.Contains("must be a whole number from 1 to 3650, not \"abc\""));
            Assert.Equal("Degraded", await admin.GetStringAsync("/health", Ct));
            await factory.SetModule("probe", disabled: true);
            Assert.Equal("Healthy", await admin.GetStringAsync("/health", Ct));
            await factory.SetModule("probe");
        }

        using (var factory = Start("30"))
        {
            var client = await factory.CreateSessionClient("anna");
            Assert.Equal("30", (await client.GetFromJsonAsync<Dictionary<string, string>>("/api/probe/settings", Ct))!["days"]);
            Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
        }

        ToolboxFactory Start(string? days)
        {
            var factory = new ToolboxFactory(dataDirectory: Path.Combine(_folder, "data"))
            {
                ModulesDirectory = Path.Combine(_folder, "modules"), Packages = ["probe", "other"],
                Manifest = json => Declare(json, ("days", 1, 3650, 7)),
            };
            if (days is not null)
                factory.Settings[Days] = days;
            return factory;
        }
    }

    /// <summary>Was das Image mitbringt, wird trotzdem installiert. Sonst fehlte es auf der Seite „Module“ ohne ein Wort.</summary>
    [Fact]
    public async Task An_invalid_value_shows_up_for_a_module_from_the_image_too()
    {
        var image = Path.Combine(_folder, "image");
        TestPackages.Zip(image, "probe", manifest: json => Declare(json, ("days", 1, 3650, 7)));
        using var factory = new ToolboxFactory { Settings = { ["Modules:Packages"] = image, [Days] = "0" } };
        var admin = await factory.CreateAdminClient("anna");
        var (active, error) = await StateOf(admin, "probe");
        Assert.False(active);
        Assert.Contains("nicht \"0\"", error);
    }

    /// <summary>Die alte Version kennt die Einstellung noch nicht, die neue liegt schon im Image. Das Log darf sie nicht für wirkungslos erklären.</summary>
    [Fact]
    public async Task Setting_that_comes_with_the_image_is_not_called_useless()
    {
        var image = Path.Combine(_folder, "image");
        TestPackages.Zip(image, "probe", "1.1.0", manifest: json => Declare(json, ("days", 1, 3650, 7)));
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"], Settings = { ["Modules:Packages"] = image, [Days] = "30" },
        };
        var client = await factory.CreateSessionClient("anna");
        for (var i = 0; i < 1000 && await client.GetStringAsync("/api/probe/version", Ct) != "1.1.0"; i++)
            await Task.Delay(20, Ct);

        Assert.Equal("30", (await client.GetFromJsonAsync<Dictionary<string, string>>("/api/probe/settings", Ct))!["days"]);
        Assert.DoesNotContain(factory.LogMessages, line => line.Contains("no effect"));
    }

    /// <summary>Etwa das Aufräumen begänne sonst, bevor der Kern das Modul gesperrt hat.</summary>
    [Fact]
    public async Task No_service_starts_before_the_check()
    {
        var first = new FirstService();
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"], Settings = { [Days] = "abc" }, Manifest = json => Declare(json, ("days", 1, 3650, 7)),
            ReplaceServices = services => services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(provider =>
            {
                first.Catalog = provider.GetRequiredService<ModuleCatalog>();
                return first;
            })),
        };
        await factory.CreateSessionClient("anna");
        Assert.False(first.WasActive);
    }

    private sealed class FirstService : IHostedService
    {
        public ModuleCatalog? Catalog { get; set; }

        public bool? WasActive { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            WasActive = Catalog!.Find("probe")!.IsActive;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task Update_with_a_new_setting_that_does_not_fit_leaves_the_running_module_alone()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Settings = { [Days] = "abc" } };
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/probe/version", Ct));
        var starts = factory.ModuleStarts;
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        var package = await PrepareAsync(factory, "probe", "1.1.0", 2);

        var refused = await RefusedAsync(() => installer.Update(package, new JobOwner("anna")));

        Assert.Contains("1 to 3650, not \"abc\"", refused);
        Assert.True(factory.ModuleIsRunning("probe"));
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/probe/version", Ct));
        Assert.Equal(starts, factory.ModuleStarts);
        Assert.False(Directory.Exists(Path.Combine(factory.DataDirectory, "backups", "probe")));
    }

    [Fact]
    public async Task Refused_installation_leaves_nothing_behind()
    {
        using var factory = new ToolboxFactory { Settings = { ["Modules:Settings:neu:days"] = "abc" } };
        await factory.CreateSessionClient("anna");
        var package = await PrepareAsync(factory, "neu", "1.0.0", 1);

        var refused = await RefusedAsync(() => factory.Services.GetRequiredService<ModuleInstaller>().Install(
            package, new ModuleRules(true, true, [], []), new JobOwner("anna")));

        Assert.Contains("not \"abc\"", refused);
        Assert.False(Directory.Exists(Path.Combine(factory.ModulesDirectory, "neu")));
        Assert.Null(factory.Services.GetRequiredService<ModuleCatalog>().Find("neu"));
        await factory.WithDatabase(async db => Assert.False(await db.Modules.AnyAsync(m => m.ModuleId == "neu", Ct)));
    }

    /// <summary>Zurück geht es nur zu einer Version, die mit den Werten von heute läuft.</summary>
    [Fact]
    public async Task Going_back_to_a_version_the_value_does_not_fit_is_refused()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Manifest = json => Declare(json, ("days", 1, 10, 7)) };
        var client = await factory.CreateSessionClient("anna");
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        await installer.Update(await PrepareAsync(factory, "probe", "1.1.0", 1), new JobOwner("anna"));
        Assert.Null(installer.Job!.Error);
        // Nach der Probe beim Einspielen schläft es.
        Assert.Equal("1.1.0", await client.GetStringAsync("/api/probe/version", Ct));
        factory.Services.GetRequiredService<IConfiguration>()[Days] = "30";
        var starts = factory.ModuleStarts;

        Assert.Contains("1 to 10, not \"30\"", await RefusedAsync(() => installer.GoBack("probe", new JobOwner("anna"))));

        Assert.Equal("1.1.0", await client.GetStringAsync("/api/probe/version", Ct));
        Assert.Equal(starts, factory.ModuleStarts);
    }

    /// <summary>Eine appsettings.json liest .NET auch im Betrieb neu.</summary>
    [Fact]
    public async Task Value_that_stops_fitting_later_prevents_the_next_start()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Manifest = json => Declare(json, ("days", 1, 10, 7)) };
        var client = await factory.CreateSessionClient("anna");
        await factory.Services.GetRequiredService<ModuleProcesses>().StopAsync("probe", Ct);
        factory.Services.GetRequiredService<IConfiguration>()[Days] = "abc";
        var starts = factory.ModuleStarts;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/probe/ping", Ct)).StatusCode);
        Assert.Equal(starts, factory.ModuleStarts);
    }

    private Task<PreparedPackage> PrepareAsync(ToolboxFactory factory, string id, string version, int dataVersion)
        => factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_folder, id, version, dataVersion, manifest: json => Declare(json, ("days", 1, 3650, 7))),
            PackageOrigin.Image, NetworkReach.Anywhere, Ct);

    /// <summary>Abgelehnt wird sofort, bevor ein Auftrag beginnt.</summary>
    private static async Task<string> RefusedAsync(Func<Task<InstallJob>> start)
        => Text.From(await Assert.ThrowsAsync<RejectedException>(start)).In(Languages.English);

    private static async Task<(bool Active, string? Error)> StateOf(HttpClient admin, string id)
    {
        var module = (await admin.GetFromJsonAsync<JsonElement>("/api/modules/admin", Ct))
            .GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);
        return (module.GetProperty("active").GetBoolean(), module.GetProperty("error").GetString());
    }

    private static OperatorSettings Settings(params (string Key, string? Value)[] entries)
        => new(new ConfigurationBuilder().AddInMemoryCollection(entries.ToDictionary(e => e.Key, e => e.Value)).Build());

    private static ModuleManifest Manifest(string id, params (string Id, long Min, long Max, long Default)[] settings)
    {
        var json = new JsonObject
        {
            ["contract"] = "1.0", ["id"] = id, ["name"] = "Test", ["description"] = "Test", ["version"] = "1.0.0", ["run"] = "a.dll",
        };
        Declare(json, settings);
        return ModuleManifest.Parse(JsonSerializer.SerializeToUtf8Bytes(json));
    }

    private static void Declare(JsonObject json, params (string Id, long Min, long Max, long Default)[] settings)
        => json["settings"] = new JsonArray([.. settings.Select(setting => new JsonObject
        {
            ["id"] = setting.Id, ["type"] = "number", ["min"] = setting.Min, ["max"] = setting.Max, ["default"] = setting.Default,
        })]);
}
