using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Toolbox.Client;

namespace Toolbox.Tests;

/// <summary>Was ein Admin an den Modulen sieht und ändert.</summary>
public sealed class ModuleAdministrationTests : IDisposable
{
    private const string Overview = "/api/modules/admin";
    private const string GoodAccess = "/api/modules/good/access";

    private static readonly ModuleRules Open = new(true, true, [], []);

    private readonly ToolboxFactory _factory = new(["good", "other", "throws"]) { Settings = { ["Auth:Groups"] = "true" } };

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_admins_with_a_session_may_manage()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        var user = await _factory.CreateSessionClient("bert");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent), await Try(admin));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), await Try(user));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), await Try(token));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), await Try(agent));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), await Try(_factory.CreateAnonymousClient()));

        static async Task<(HttpStatusCode Read, HttpStatusCode Write)> Try(HttpClient client) => (
            (await client.GetAsync(Overview, Ct)).StatusCode,
            (await client.PutAsJsonAsync(GoodAccess, Open, Ct)).StatusCode);
    }

    [Fact]
    public async Task Admin_can_also_be_a_member_of_the_group()
    {
        _factory.Settings["Auth:AdminGroup"] = "chefs";
        await _factory.CreateAdminClient("anna");
        var bert = await _factory.CreateSessionClient("bert", "chefs");

        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync(Overview, Ct)).StatusCode);
        Assert.Equal((true, false), await AdminAndSetup(bert));
    }

    [Fact]
    public async Task Token_of_an_admin_does_not_look_like_one()
    {
        await _factory.CreateAdminClient("anna");

        Assert.Equal((false, false), await AdminAndSetup(await _factory.CreateTokenClient("anna", "good")));
    }

    [Fact]
    public async Task Rules_are_replaced_as_a_whole()
    {
        var http = await _factory.CreateAdminClient("anna");
        var client = new ToolboxClient(http);
        var bert = await _factory.CreateSessionClient("bert");
        var bertId = await _factory.UserId("bert");

        await client.SetModuleRulesAsync("good", new ModuleRules(true, false, [bertId], ["familie", "familie"]), Ct);
        AssertRules(new ModuleRules(true, false, [bertId], ["familie"]), await Rules(client, "good"));
        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync("/api/good/ping", Ct)).StatusCode);

        var second = new ModuleRules(true, false, [await _factory.UserId("anna")], []);
        await client.SetModuleRulesAsync("good", second, Ct);
        AssertRules(second, await Rules(client, "good"));
        AssertRules(Open, await Rules(client, "other"));
        Assert.Equal(HttpStatusCode.Forbidden, (await bert.GetAsync("/api/good/ping", Ct)).StatusCode);

        await client.SetModuleRulesAsync("good", Open with { Enabled = false }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/good/ping", Ct)).StatusCode);
    }

    [Fact]
    public async Task Everyone_keeps_the_list_for_later()
    {
        var client = new ToolboxClient(await _factory.CreateAdminClient("anna"));
        var bert = await _factory.CreateSessionClient("bert");
        var rules = new ModuleRules(true, true, [await _factory.UserId("anna")], ["familie"]);

        await client.SetModuleRulesAsync("good", rules, Ct);

        AssertRules(rules, await Rules(client, "good"));
        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync("/api/good/ping", Ct)).StatusCode);
    }

    public static TheoryData<string> BadRules =>
    [
        "null",
        "{}",
        """{"enabled":true,"everyone":false,"users":[]}""",
        """{"enabled":true,"everyone":false,"users":null,"groups":[]}""",
        """{"everyone":true,"users":[],"groups":[]}""",
        """{"enabled":true,"everyone":false,"users":["0190a000-0000-7000-8000-000000000000"],"groups":[]}""",
        """{"enabled":true,"everyone":false,"users":[],"groups":[null]}""",
        """{"enabled":true,"everyone":false,"users":[],"groups":["  "]}""",
        $$"""{"enabled":true,"everyone":false,"users":[],"groups":["{{new string('g', 201)}}"]}""",
        $$"""{"enabled":true,"everyone":false,"users":[],"groups":[{{string.Join(',', Enumerable.Range(0, 201).Select(i => $"\"g{i}\""))}}]}""",
    ];

    [Theory]
    [MemberData(nameof(BadRules))]
    public async Task Bad_rules_are_refused(string json)
    {
        var http = await _factory.CreateAdminClient("anna");
        var client = new ToolboxClient(http);
        var before = new ModuleRules(true, false, [], ["familie"]);
        await client.SetModuleRulesAsync("good", before, Ct);

        var response = await http.PutAsync(
            GoodAccess, new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertRules(before, await Rules(client, "good"));
    }

    [Fact]
    public async Task Unknown_module_is_not_found()
    {
        var client = new ToolboxClient(await _factory.CreateAdminClient("anna"));

        var error = await Assert.ThrowsAsync<ToolboxException>(() => client.SetModuleRulesAsync("gibtsnicht", Open, Ct));

        Assert.Equal(ToolboxError.NotFound, error.Error);
        await _factory.WithDatabase(async db => Assert.False(await db.Modules.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Overview_lists_broken_and_disabled_modules_too()
    {
        var client = new ToolboxClient(await _factory.CreateAdminClient("anna", "familie", "eltern"));
        await _factory.CreateSessionClient("bert", "familie");
        await _factory.WithDatabase(db => db.Users.Where(u => u.Name == "bert")
            .ExecuteUpdateAsync(user => user.SetProperty(u => u.Disabled, true), Ct));
        await client.SetModuleRulesAsync("other", new ModuleRules(false, false, [], ["nur-hier"]), Ct);

        var overview = await client.GetModuleOverviewAsync(Ct);

        Assert.Equal(["good", "other", "throws"], overview.Modules.Select(m => m.Id));
        Assert.Equal([true, true, false], overview.Modules.Select(m => m.Active));
        Assert.Contains("Testfehler", overview.Modules[2].Error);
        Assert.False(overview.Modules[1].Rules.Enabled);
        Assert.Equal([("anna", false), ("bert", true)], overview.Users.Select(u => (u.Name, u.Disabled)));
        Assert.Equal(["eltern", "familie", "nur-hier"], overview.Groups);
        Assert.True(overview.GroupsEnabled);
    }

    /// <summary>Ein Ordner ist kein Modul und lässt sich nicht schalten.</summary>
    [Fact]
    public async Task Unreadable_module_path_is_not_offered()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix-Rechte");
        using var folder = new UnreadableFolder();
        _factory.Settings["Modules:Paths:1"] = folder.Path;
        var client = new ToolboxClient(await _factory.CreateAdminClient("anna"));

        Assert.Equal(["good", "other", "throws"], (await client.GetModuleOverviewAsync(Ct)).Modules.Select(m => m.Id));
    }

    [Fact]
    public async Task Changes_are_logged()
    {
        var client = new ToolboxClient(await _factory.CreateAdminClient("anna"));
        var id = await _factory.UserId("anna");

        await client.SetModuleRulesAsync("good", new ModuleRules(false, false, [id], ["familie"]), Ct);

        Assert.Contains(_factory.LogMessages, m => m.Contains("Module good") && m.Contains("anna") && m.Contains($"{id}")
            && m.Contains("enabled: False") && m.Contains("everyone: False") && m.Contains("familie"));
    }

    private static async Task<ModuleRules> Rules(ToolboxClient client, string id)
        => (await client.GetModuleOverviewAsync(Ct)).Modules.Single(m => m.Id == id).Rules;

    private static void AssertRules(ModuleRules expected, ModuleRules actual)
    {
        Assert.Equal((expected.Enabled, expected.Everyone), (actual.Enabled, actual.Everyone));
        Assert.Equal(expected.Users, actual.Users);
        Assert.Equal(expected.Groups, actual.Groups);
    }

    private static async Task<(bool Admin, bool Setup)> AdminAndSetup(HttpClient client)
    {
        var me = await new ToolboxClient(client).GetMeAsync(Ct);
        return (me.Admin, me.Setup);
    }
}
