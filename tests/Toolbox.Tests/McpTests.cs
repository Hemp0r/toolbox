using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Host.Auth;
using Toolbox.Host.Mcp;

namespace Toolbox.Tests;

/// <summary>Der MCP-Server des Kerns und die Werkzeuge der Module darin, mit dem echten MCP-Client.</summary>
public sealed class McpTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good", "other"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agent_lists_and_calls_tools()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: true);

        var tools = await agent.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(["good_change", "good_crash", "good_ping"], tools.Select(t => t.Name).Order());
        var ping = tools.Single(t => t.Name == "good_ping").ProtocolTool;
        Assert.Equal("Antwortet mit pong.", ping.Description);
        Assert.True(ping.Annotations!.ReadOnlyHint);
        Assert.False(tools.Single(t => t.Name == "good_change").ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.Equal("pong anna", Text(await Call(agent, "good_ping")));
    }

    [Fact]
    public async Task Read_only_agent_cannot_see_or_call_write_tools()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: false);
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(["good_crash", "good_ping"], (await agent.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order());
        await Assert.ThrowsAnyAsync<McpException>(() => Call(agent, "good_change"));
        Assert.Equal("0", await session.GetStringAsync("/api/good/changes", Ct));

        await using var writer = await _factory.CreateMcpClient("anna", "good", write: true);
        await Call(writer, "good_change");
        Assert.Equal("1", await session.GetStringAsync("/api/good/changes", Ct));
    }

    [Fact]
    public async Task Mcp_is_missing_on_the_normal_port()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");

        foreach (var client in new[] { session, token })
            Assert.Equal(HttpStatusCode.NotFound, await List(client));
    }

    [Fact]
    public async Task One_address_offers_the_tools_of_all_modules_in_the_token()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: false, "other");

        Assert.Equal(["good_crash", "good_ping", "other_crash", "other_ping"],
            (await agent.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order());
        Assert.Equal("pong anna", Text(await Call(agent, "good_ping")));
        Assert.Equal("pong anna", Text(await Call(agent, "other_ping")));
    }

    [Fact]
    public async Task Tools_of_other_modules_stay_out_of_reach()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "other", write: true);
        var session = await _factory.CreateSessionClient("anna");

        Assert.All(await agent.ListToolsAsync(cancellationToken: Ct), t => Assert.StartsWith("other_", t.Name));
        await Assert.ThrowsAnyAsync<McpException>(() => Call(agent, "good_change"));
        Assert.Equal("0", await session.GetStringAsync("/api/good/changes", Ct));
    }

    /// <summary>Am MCP-Port gibt es nur /mcp, also auch keine Modulroute wie "/{name}".</summary>
    [Theory]
    [InlineData("/api/good/mcp")]
    [InlineData("/api/good/x")]
    public async Task Agent_never_reaches_a_normal_route(string path)
    {
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await agent.DeleteAsync(path, Ct)).StatusCode);
        Assert.Equal("0", await session.GetStringAsync("/api/good/changes", Ct));
        await session.DeleteAsync("/api/good/x", Ct);
        Assert.Equal("1", await session.GetStringAsync("/api/good/changes", Ct));
    }

    [Fact]
    public async Task Revoked_token_stops_working_at_once()
    {
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        var session = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.OK, await List(agent));

        var token = Assert.Single((await session.GetFromJsonAsync<TokenInfo[]>("/api/tokens", Ct))!);
        await session.DeleteAsync($"/api/tokens/{token.Id}", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, await List(agent));
    }

    [Theory]
    [InlineData("notools", "keine MCP-Werkzeuge")]
    [InlineData("badtool", "falsch")]
    [InlineData("doubletool", "doubletool_a")]
    [InlineData("toolthrows", "Testfehler in MapTools")]
    [InlineData("anonymous", "AllowAnonymous")]
    public async Task Rejected_module_has_neither_routes_nor_tools(string id, string error)
    {
        using var factory = new ToolboxFactory(["good", id]);
        var session = await factory.CreateSessionClient("anna");

        var modules = await session.GetFromJsonAsync<JsonElement>("/api/modules", Ct);
        var module = modules.EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);

        Assert.False(module.GetProperty("active").GetBoolean());
        Assert.Contains(error, module.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync($"/api/{id}/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/good/ping", Ct)).StatusCode);
        // Für ein abgelehntes Modul gibt es kein Token, deshalb hier direkt mit einem, das es nennt.
        var both = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new(ToolboxClaims.Module, "good"), new(ToolboxClaims.Module, id), new(ToolboxClaims.Write, "true"),
        ]));
        Assert.Equal(["good_change", "good_crash", "good_ping"],
            factory.Services.GetRequiredService<McpTools>().For(both, new HashSet<string> { "good", id }).Select(t => t.ProtocolTool.Name).Order());
        await using var agent = await factory.CreateMcpClient("anna", "good", write: false);
        Assert.Equal("pong anna", Text(await Call(agent, "good_ping")));
    }

    [Fact]
    public async Task Unexpected_error_hides_details()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "good", write: false);

        var result = await Call(agent, "good_crash");

        Assert.True(result.IsError);
        Assert.Equal("Unerwarteter Fehler. Die Ursache steht im Log der Toolbox.", Text(result));
        Assert.Contains(_factory.LogMessages, m => m.Contains("good_crash") && m.Contains("geheim"));
        Assert.Equal("pong anna", Text(await Call(agent, "good_ping")));
    }

    [Fact]
    public async Task Mcp_is_not_in_the_api_description()
    {
        var session = await _factory.CreateSessionClient("anna");

        Assert.DoesNotContain("/mcp", await session.GetStringAsync("/openapi/v1.json", Ct));
    }

    private static async Task<CallToolResult> Call(McpClient agent, string tool)
        => await agent.CallToolAsync(tool, cancellationToken: Ct);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static async Task<HttpStatusCode> List(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        return (await client.SendAsync(request, Ct)).StatusCode;
    }
}
