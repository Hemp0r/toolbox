using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

/// <summary>Wer ein Modul benutzen darf und was von einem abgeschalteten übrig bleibt, je Weg in die Toolbox.</summary>
public sealed class ModuleAccessTests : IDisposable
{
    private const string Ping = "/api/good/ping";

    private readonly ToolboxFactory _factory = new(["good", "other", "snippets"]) { Settings = { ["Auth:Groups"] = "true" } };

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_settings_everyone_may_use_everything()
    {
        var anna = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.OK, await Get(anna));
        Assert.Equal(["good", "other", "snippets"], await Modules(anna));
    }

    [Fact]
    public async Task Restricted_module_is_for_listed_users_and_groups()
    {
        var anna = await _factory.CreateSessionClient("anna");
        var bert = await _factory.CreateSessionClient("bert", "familie");
        var carl = await _factory.CreateSessionClient("carl", "freunde");
        await _factory.SetModule("good", restricted: true, users: [await _factory.UserId("anna")], groups: ["familie"]);

        Assert.Equal(HttpStatusCode.OK, await Get(anna));
        Assert.Equal(HttpStatusCode.OK, await Get(bert));
        Assert.Equal(HttpStatusCode.Forbidden, await Get(carl));
    }

    /// <summary>Eine Gruppe, die wie eine Nutzer-ID heißt, macht niemanden zu diesem Nutzer.</summary>
    [Fact]
    public async Task Users_and_groups_are_kept_apart()
    {
        var anna = await _factory.CreateSessionClient("anna");
        var id = await _factory.UserId("anna");
        var bert = await _factory.CreateSessionClient("bert", $"{id}");
        await _factory.SetModule("good", restricted: true, users: [id]);

        Assert.Equal(HttpStatusCode.OK, await Get(anna));
        Assert.Equal(HttpStatusCode.Forbidden, await Get(bert));
    }

    [Fact]
    public async Task Stored_groups_grant_nothing_when_switched_off()
    {
        using var factory = new ToolboxFactory();
        var anna = await factory.CreateSessionClient("anna");
        await factory.WithDatabase(async db =>
        {
            db.Users.Single().Groups = ["familie"];
            await db.SaveChangesAsync(Ct);
        });
        await factory.SetModule("good", restricted: true, groups: ["familie"]);

        Assert.Equal(HttpStatusCode.Forbidden, await Get(anna));
    }

    [Fact]
    public async Task Restricted_to_nobody_locks_out_admins_too()
    {
        var anna = await _factory.CreateSessionClient("anna");
        await _factory.WithDatabase(async db =>
        {
            db.Users.Single().IsAdmin = true;
            await db.SaveChangesAsync(Ct);
        });
        await _factory.SetModule("good", restricted: true);

        Assert.Equal(HttpStatusCode.Forbidden, await Get(anna));
    }

    [Fact]
    public async Task Withdrawn_access_stops_session_token_and_agent_at_the_next_request()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: true);
        Assert.Equal(HttpStatusCode.OK, await Get(session));
        Assert.Equal(HttpStatusCode.OK, await Get(token));
        await agent.CallToolAsync("good_ping", cancellationToken: Ct);

        await _factory.SetModule("good", restricted: true);

        Assert.Equal(HttpStatusCode.Forbidden, await Get(session));
        Assert.Equal(HttpStatusCode.Forbidden, await Get(token));
        await AssertNoTools(agent);
    }

    [Fact]
    public async Task Disabled_module_is_gone_and_comes_back()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: true);
        await session.DeleteAsync("/api/good/x", Ct);

        // Abgeschaltet geht vor gesperrt: sonst verriete die Antwort, dass es das Modul noch gibt.
        await _factory.SetModule("good", disabled: true, restricted: true);

        foreach (var client in new[] { session, token })
        {
            Assert.Equal(HttpStatusCode.NotFound, await Get(client));
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/good/heavy?mode=ok", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/good/x", Ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/other/ping", Ct)).StatusCode);
        await AssertNoTools(agent);

        await _factory.SetModule("good");

        Assert.Equal("1", await session.GetStringAsync("/api/good/changes", Ct));
        Assert.Equal(HttpStatusCode.OK, await Get(token));
        await agent.CallToolAsync("good_ping", cancellationToken: Ct);
    }

    [Fact]
    public async Task Disabled_module_does_not_reveal_itself_without_login()
    {
        await _factory.SetModule("good", disabled: true);

        Assert.Equal(HttpStatusCode.Unauthorized, await Get(_factory.CreateAnonymousClient()));
    }

    [Fact]
    public async Task Module_list_names_only_usable_modules()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        await _factory.SetModule("good", restricted: true);
        await _factory.SetModule("other", disabled: true);

        Assert.Equal(["snippets"], await Modules(session));
        Assert.Equal(["snippets"], await Modules(token));
    }

    [Fact]
    public async Task Token_can_only_name_usable_modules()
    {
        var session = await _factory.CreateSessionClient("anna");
        await _factory.SetModule("good", restricted: true);
        await _factory.SetModule("other", disabled: true);

        foreach (var module in new[] { "good", "other" })
        {
            var response = await session.PostAsJsonAsync("/api/tokens", new CreateTokenRequest("test", [module], null), Ct);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.EndsWith(": snippets.", errors.GetProperty("modules")[0].GetString());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Desktop_app_cannot_connect_without_snippets(bool disabled)
    {
        var session = await _factory.CreateSessionClient("anna");
        await _factory.SetModule("snippets", disabled, restricted: !disabled);

        var response = await session.PostAsJsonAsync("/api/connect", new { challenge = new string('A', 43), name = "Test" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("nicht aktiv", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Disabled_broken_module_does_not_degrade_health()
    {
        using var factory = new ToolboxFactory(["good", "throws"]);
        var client = factory.CreateAnonymousClient();
        Assert.Equal("Degraded", await client.GetStringAsync("/health", Ct));

        await factory.SetModule("throws", disabled: true);

        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
    }

    private static async Task<HttpStatusCode> Get(HttpClient client) => (await client.GetAsync(Ping, Ct)).StatusCode;

    private static async Task<IEnumerable<string>> Modules(HttpClient client)
        => (await client.GetFromJsonAsync<JsonElement>("/api/modules", Ct))
            .EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order();

    private static async Task AssertNoTools(McpClient agent)
    {
        Assert.Empty(await agent.ListToolsAsync(cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<McpException>(
            async () => await agent.CallToolAsync("good_ping", cancellationToken: Ct));
    }
}
