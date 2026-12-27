using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Abstractions;
using Toolbox.Host.Mcp;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Werkzeuge eines Moduls im eigenen Prozess. Ein Agent merkt keinen Unterschied zu denen im Kern.</summary>
public sealed class ModuleToolsTests : IDisposable
{
    private readonly ToolboxFactory _factory = new() { Packages = ["probe"] };

    private string Folder => Path.Combine(_factory.ModulesDirectory, "probe");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Package_tools_look_like_core_tools()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: true);
        var tools = new ModuleTools();
        new ProbeModule("probe").MapTools(tools);
        // Der Kern muss die Dienste des Moduls kennen, sonst hielte er sie für Parameter.
        await using var app = Toolbox.Module.ModuleHost.Build(new ProbeModule("probe"), new Toolbox.Module.ModuleSettings(
            "probe", "1.0.0", 1, "serve", "/tmp/egal", "x", "/tmp", "/tmp"));
        var core = new McpTools(app.Services, NullLogger<McpTools>.Instance);
        core.Add("probe", tools);

        var listed = await agent.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(core.All.Count(), listed.Count);
        foreach (var expected in core.All.Select(tool => tool.ProtocolTool))
        {
            var actual = listed.Single(tool => tool.Name == expected.Name).ProtocolTool;
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected), JsonSerializer.SerializeToNode(actual)),
                JsonSerializer.Serialize(expected) + "\n" + JsonSerializer.Serialize(actual));
        }
    }

    [Fact]
    public async Task Agent_calls_a_tool()
    {
        await using var agent = await _factory.CreateMcpClient("Jürgen ß", "probe", write: true);
        Assert.Equal("Grüße an Jürgen ß", Text(await Call(agent, "probe_text")));
        Assert.Equal("agent", Text(await Call(agent, "probe_caller")));
        Assert.Equal("""{"text":"Größe von „ä“","count":1}""", Text(await Call(agent, "probe_add", ("text", "ä"))));
        await Call(agent, "probe_add", ("text", "zwei"));
        // Wie im Kern wird aus jedem Text ein eigener Abschnitt. Die Reihenfolge ist in derselben Millisekunde zufällig.
        Assert.Equal(["ä", "zwei"],
            (await Call(agent, "probe_list")).Content.Select(block => Assert.IsType<TextContentBlock>(block).Text).Order());
        Assert.Single((await Call(agent, "probe_list", ("max", 1))).Content);
        var nothing = await Call(agent, "probe_nothing");
        Assert.Empty(nothing.Content);
        Assert.NotEqual(true, nothing.IsError);
    }

    [Fact]
    public async Task Rights_apply()
    {
        await using var reader = await _factory.CreateMcpClient("anna", "probe", write: false);
        await using var other = await _factory.CreateMcpClient("anna", "good", write: true);
        var names = (await reader.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToList();
        Assert.Contains("probe_list", names);
        Assert.DoesNotContain("probe_add", names);
        Assert.DoesNotContain(await other.ListToolsAsync(cancellationToken: Ct), tool => tool.Name.StartsWith("probe_"));

        await _factory.SetModule("probe", disabled: true);
        Assert.Empty(await reader.ListToolsAsync(cancellationToken: Ct));
        await _factory.SetModule("probe", restricted: true);
        Assert.Empty(await reader.ListToolsAsync(cancellationToken: Ct));
        var starts = _factory.ModuleStarts;
        await Assert.ThrowsAnyAsync<Exception>(() => Call(reader, "probe_list"));
        Assert.Equal(starts, _factory.ModuleStarts);
    }

    [Fact]
    public async Task Rejection_reaches_the_agent()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: true);
        AssertError("Der Text fehlt.", await Call(agent, "probe_add", ("text", "")));
        AssertError("Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.",
            await Call(agent, "probe_list", ("max", "viele")));
    }

    [Fact]
    public async Task Unexpected_error_hides_details()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: false);
        AssertError("Unerwarteter Fehler. Die Ursache steht im Log der Toolbox.", await Call(agent, "probe_fail"));
    }

    [Fact]
    public async Task Huge_result_is_an_error()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: false);
        AssertError("Das Ergebnis ist zu groß, erlaubt sind 10 MB.", await Call(agent, "probe_huge"));
    }

    [Fact]
    public async Task Slow_or_broken_module_is_named()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: false);
        var call = Call(agent, "probe_slow");
        for (var i = 0; i < 500 && _factory.Counts.Waiting == 0; i++)
            await Task.Delay(10, Ct);
        _factory.Clock.Advance(TimeSpan.FromSeconds(90));
        AssertError("„Probe“ hat nicht rechtzeitig geantwortet.", await call);

        _factory.Clock.Advance(TimeSpan.FromMinutes(10));
        for (var i = 0; i < 500 && _factory.ModuleIsRunning("probe"); i++)
            await Task.Delay(10, Ct);
        FakeProcess.WriteVersion(Path.Combine(Folder, "data"), 9);
        AssertError("„Probe“ startet gerade nicht. Versuch es gleich noch einmal.", await Call(agent, "probe_text"));
    }

    [Fact]
    public async Task Listing_does_not_wake_the_module()
    {
        await using (var agent = await _factory.CreateMcpClient("anna", "probe", write: false))
            Assert.NotEmpty(await agent.ListToolsAsync(cancellationToken: Ct));
        // Einmal, um die Beschreibung zu holen.
        Assert.Equal(1, _factory.ModuleStarts);
        Assert.False(_factory.ModuleIsRunning("probe"));
        Assert.True(File.Exists(Path.Combine(Folder, "packages", TestPackages.FolderName + ".json")));

        using var restarted = _factory.WithWebHostBuilder(_ => { });
        restarted.CreateClient().Dispose();
        Assert.Equal(1, _factory.ModuleStarts);
    }

    [Theory]
    [InlineData("""{"id":"probe","version":"1.0.0","tools":[{"name":"other_list","description":"x","writes":false,"destructive":false,"inputSchema":{"type":"object"}}]}""", "other_list")]
    [InlineData("""{"id":"probe","version":"1.0.0","tools":[{"name":"probe_list","description":"x","writes":false,"destructive":false,"inputSchema":5}]}""", "Einhängen fehlgeschlagen")]
    [InlineData("""{"id":"probe","version":"1.0.0","tools":[{}]}""", "ungültig")]
    public async Task Bad_tool_disables_the_module(string description, string error)
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe");
        await File.WriteAllTextAsync(Path.Combine(Folder, "packages", TestPackages.FolderName + ".json"), description, Ct);
        var admin = await _factory.CreateAdminClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/probe/ping", Ct)).StatusCode);
        var module = (await admin.GetFromJsonAsync<JsonElement>("/api/modules/admin", Ct))
            .GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("id").GetString() == "probe");
        Assert.False(module.GetProperty("active").GetBoolean());
        Assert.Contains(error, module.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("null")]
    [InlineData("""{"id":"probe","version":"0.9.0","tools":[]}""")]
    [InlineData("""{"id":"probe","version":"1.0.0"}""")]
    public async Task Unusable_description_is_fetched_again(string description)
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe", manifest: json => json.Remove("cleanupHours"));
        var file = Path.Combine(Folder, "packages", TestPackages.FolderName + ".json");
        await File.WriteAllTextAsync(file, description, Ct);
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: false);
        Assert.Contains(await agent.ListToolsAsync(cancellationToken: Ct), tool => tool.Name == "probe_list");
        Assert.Contains("probe_list", await File.ReadAllTextAsync(file, Ct));
    }

    [Fact]
    public async Task Module_that_cannot_describe_itself_says_why()
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe");
        FakeProcess.WriteVersion(Directory.CreateDirectory(Path.Combine(Folder, "data")).FullName, 9);
        var client = await _factory.CreateSessionClient("anna");
        // Kein 404: Der Kern versucht es weiter.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/probe/ping", Ct)).StatusCode);
        Assert.Contains("Die Daten sind auf Stand 9", await client.GetStringAsync("/api/modules", Ct));
        Assert.Equal("Degraded", await client.GetStringAsync("/health", Ct));
    }

    [Fact]
    public async Task Module_without_tools_is_fine()
    {
        TestPackages.Install(_factory.ModulesDirectory, "probe");
        await File.WriteAllTextAsync(
            Path.Combine(Folder, "packages", TestPackages.FolderName + ".json"), """{"id":"probe","version":"1.0.0","tools":[]}""", Ct);
        var client = await _factory.CreateSessionClient("anna");
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));

        using var core = new ToolboxFactory(["notools"]);
        Assert.Equal(HttpStatusCode.OK,
            (await (await core.CreateSessionClient("anna")).GetAsync("/api/notools/ping", Ct)).StatusCode);
    }

    private static void AssertError(string message, CallToolResult result)
    {
        Assert.True(result.IsError);
        Assert.Equal(message, Text(result));
    }

    private static async Task<CallToolResult> Call(McpClient agent, string tool, params (string Name, object? Value)[] arguments)
        => await agent.CallToolAsync(tool, arguments.ToDictionary(a => a.Name, a => a.Value), cancellationToken: Ct);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
}
