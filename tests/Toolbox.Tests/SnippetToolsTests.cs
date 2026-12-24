using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Toolbox.Tests;

/// <summary>Die Werkzeuge des Moduls Snippets, so wie ein Agent sie benutzt.</summary>
public sealed class SnippetToolsTests : IDisposable
{
    private const string Gone = "Das gibt es nicht oder nicht mehr.";

    private readonly ToolboxFactory _factory = new(["snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agent_creates_reads_changes_and_deletes()
    {
        await using var agent = await Agent();
        var session = await _factory.CreateSessionClient("anna");

        var id = (await Read(agent, "snippets_create", new() { ["content"] = "Hallo", ["title"] = "Gruß" }))
            .GetProperty("id").GetString()!;
        var listed = (await Read(agent, "snippets_list")).GetProperty("items");
        var got = await Read(agent, "snippets_get", new() { ["id"] = id });
        var latest = await Read(agent, "snippets_latest");
        var changed = await Read(agent, "snippets_update", new() { ["id"] = id, ["pinned"] = true });

        Assert.Equal(("Hallo", "Gruß"), (listed[0].GetProperty("preview").GetString(), listed[0].GetProperty("title").GetString()));
        Assert.Equal("Hallo", got.GetProperty("content").GetString());
        Assert.Equal(id, latest.GetProperty("id").GetString());
        Assert.Equal((true, "Gruß"), (changed.GetProperty("pinned").GetBoolean(), changed.GetProperty("title").GetString()));
        Assert.Equal("Hallo", await session.GetStringAsync($"/api/snippets/{id}/raw", Ct));

        Assert.False((await Call(agent, "snippets_delete", new() { ["id"] = id })).IsError ?? false);
        Assert.Equal(0, (await session.GetFromJsonAsync<JsonElement>("/api/snippets", Ct)).GetProperty("total").GetInt32());
        Assert.Equal(Gone, await Error(agent, "snippets_latest"));
    }

    [Fact]
    public async Task Tools_say_what_they_do()
    {
        await using var writer = await Agent();
        await using var reader = await _factory.CreateMcpClient("anna", "snippets", write: false);

        var tools = (await writer.ListToolsAsync(cancellationToken: Ct)).ToDictionary(t => t.Name, t => t.ProtocolTool);

        Assert.Equal(
            ["snippets_create", "snippets_delete", "snippets_get", "snippets_latest", "snippets_list", "snippets_update"],
            tools.Keys.Order());
        Assert.Equal(["snippets_delete"], tools.Values.Where(t => t.Annotations!.DestructiveHint == true).Select(t => t.Name));
        Assert.Equal(["content"], tools["snippets_create"].InputSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(["content", "expiresAt", "pinned", "title"],
            tools["snippets_create"].InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["snippets_get", "snippets_latest", "snippets_list"],
            (await reader.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order());
    }

    [Fact]
    public async Task Text_survives_unchanged()
    {
        await using var agent = await Agent();
        const string start = "\uFEFFGrüße 👋\r\n\"\\<b>\t";
        var text = start + new string('a', 1024 * 1024 - Encoding.UTF8.GetByteCount(start));

        var id = (await Read(agent, "snippets_create", new() { ["content"] = text })).GetProperty("id").GetString();

        Assert.Equal(text, (await Read(agent, "snippets_get", new() { ["id"] = id })).GetProperty("content").GetString());
        Assert.Equal(text, (await Read(agent, "snippets_latest")).GetProperty("content").GetString());
        Assert.Equal("Ein Snippet darf höchstens 1 MiB Text enthalten.",
            await Error(agent, "snippets_create", new() { ["content"] = text + "a" }));
    }

    [Fact]
    public async Task Foreign_snippets_stay_hidden()
    {
        await using var anna = await Agent();
        await using var ben = await Agent("ben");
        var id = (await Read(anna, "snippets_create", new() { ["content"] = "privat" })).GetProperty("id").GetString();

        Assert.Equal(0, (await Read(ben, "snippets_list")).GetProperty("total").GetInt32());
        Assert.Equal(Gone, await Error(ben, "snippets_get", new() { ["id"] = id }));
        Assert.Equal(Gone, await Error(ben, "snippets_update", new() { ["id"] = id, ["title"] = "x" }));
        Assert.Equal(Gone, await Error(ben, "snippets_delete", new() { ["id"] = id }));
        Assert.Equal("privat", (await Read(anna, "snippets_get", new() { ["id"] = id })).GetProperty("content").GetString());
    }

    [Theory]
    [InlineData("snippets_create", null, null)]
    [InlineData("snippets_create", "content", null)]
    [InlineData("snippets_get", "id", "abc")]
    [InlineData("snippets_list", "page", "eins")]
    public async Task Wrong_arguments_give_a_readable_error(string tool, string? name, string? value)
    {
        await using var agent = await Agent();

        var error = await Error(agent, tool, name is null ? [] : new() { [name] = value });

        Assert.Contains(error, new[]
        {
            "Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.", "Der Inhalt darf nicht leer sein.",
        });
        Assert.Equal(0, (await Read(agent, "snippets_list")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Content_is_never_logged()
    {
        await using var agent = await Agent();
        const string secret = "streng-geheimer-text";

        await Read(agent, "snippets_create", new() { ["content"] = secret, ["title"] = secret });
        await Read(agent, "snippets_latest");
        await Error(agent, "snippets_create", new() { ["content"] = secret, ["expiresAt"] = secret });

        Assert.DoesNotContain(secret, string.Join('\n', _factory.LogMessages));
    }

    private Task<McpClient> Agent(string name = "anna") => _factory.CreateMcpClient(name, "snippets", write: true);

    private static async Task<CallToolResult> Call(McpClient agent, string tool, Dictionary<string, object?>? arguments = null)
        => await agent.CallToolAsync(tool, arguments, cancellationToken: Ct);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static async Task<JsonElement> Read(McpClient agent, string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await Call(agent, tool, arguments);
        Assert.False(result.IsError ?? false, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    private static async Task<string> Error(McpClient agent, string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await Call(agent, tool, arguments);
        Assert.True(result.IsError);
        return Text(result);
    }
}
