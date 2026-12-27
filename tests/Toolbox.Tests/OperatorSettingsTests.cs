using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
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
    public void Unknown_entries_of_installed_modules_are_named_without_their_value()
    {
        var settings = Settings(
            (Days, "30"), ("Modules:Settings:probe:day", "geheim"), ("Modules:Settings:probe:days:0", "4711"),
            ("Modules:Settings:weg:days", "1"), ("Modules:Settings:other:x", "1"));
        Assert.Equal(
            [
                "The module \"other\" has no setting \"x\", Modules__Settings__other__x has no effect",
                "The module \"probe\" has no setting \"day\", Modules__Settings__probe__day has no effect",
                "The module \"probe\" has no setting \"days__0\", Modules__Settings__probe__days__0 has no effect",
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
        // Solange "Dateien" noch im Kern läuft, gelten sie.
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
        Assert.Single(factory.LogMessages, line => line.Contains("Modules__Settings__probe__day has no effect"));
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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Update_with_a_new_setting_that_does_not_fit_is_refused(int dataVersion)
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Settings = { [Days] = "abc" } };
        var client = await factory.CreateSessionClient("anna");
        (await client.PostAsync("/api/probe/notes", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        var package = await factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_folder, "probe", "1.1.0", dataVersion, manifest: json => Declare(json, ("days", 1, 3650, 7))),
            PackageOrigin.Image, NetworkReach.Anywhere, Ct);

        await installer.Update(package, new JobOwner("anna"));

        Assert.Contains("1 to 3650, not \"abc\"", installer.Job!.Error?.In(Languages.English));
        Assert.Equal("1.0.0", await client.GetStringAsync("/api/probe/version", Ct));
        Assert.Contains("bleibt", await client.GetStringAsync("/api/probe/notes", Ct));
        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
    }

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
