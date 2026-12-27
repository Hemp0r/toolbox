using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

public class RequestLanguageTests
{
    [Theory]
    [InlineData("en;q=0.5,de", "de")]
    [InlineData("de;q=0.5,en-GB;q=0.8", "en-GB")]
    [InlineData("fr-FR,fr;q=0.9,de;q=0.2", "de")]
    [InlineData("fr", "en")]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("*", "en")]
    [InlineData(";;;", "en")]
    [InlineData("de;q=0", "en")]
    [InlineData("de;q=quatsch", "en")]
    public void Header_decides(string? header, string expected)
    {
        var context = new DefaultHttpContext();
        if (header is not null)
            context.Request.Headers.AcceptLanguage = header;

        Assert.Equal(expected, RequestLanguage.Choose(context.Request).Name);
    }

    [Fact]
    public async Task Two_requests_at_once_keep_their_language()
    {
        await using var toolbox = new ToolboxFactory();
        var client = await toolbox.CreateAdminClient("anna");

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            // Geht dem Header des Clients vor.
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/modules/uploads/{Guid.NewGuid()}");
            request.Headers.Add("Accept-Language", i % 2 == 0 ? "de" : "en");
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }));

        Assert.All(answers.Index(), answer => Assert.Contains(
            answer.Index % 2 == 0 ? "Das gibt es nicht" : "This does not exist", answer.Item));
    }

    [Fact]
    public async Task Failed_install_is_read_by_each_admin_in_their_language()
    {
        using var toolbox = new ToolboxFactory { ReplaceProcess = (_, _) => new ModuleInstallerTests.Ended(1) };
        var client = await toolbox.CreateAdminClient("anna");
        var installer = toolbox.Services.GetRequiredService<ModuleInstaller>();
        var zip = TestPackages.Zip(toolbox.DataDirectory, "neu");
        var package = await toolbox.Services.GetRequiredService<PackageStore>().PrepareAsync(zip, PackageOrigin.Image, NetworkReach.Anywhere, Ct);

        await installer.Install(package, new ModuleRules(true, true, [], []), new JobOwner("anna"));

        await Reads(client, "/api/modules/admin", "The data could not be set up", "Die Daten lie");
        // Im Log steht es nur einmal, und immer auf Englisch.
        Assert.DoesNotContain(toolbox.LogMessages, line => line.Contains("Die Daten"));
    }

    /// <summary>Wer das Modul weckt, bestimmt nicht die Sprache im Log.</summary>
    [Fact]
    public async Task Failed_start_is_logged_in_English()
    {
        using var toolbox = new ToolboxFactory { Packages = ["probe"], ReplaceProcess = (_, _) => new ModuleInstallerTests.Ended(1) };
        var client = await toolbox.CreateAdminClient("anna");
        client.DefaultRequestHeaders.AcceptLanguage.Clear();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de");

        await client.GetAsync("/api/probe/ping", Ct);

        var line = toolbox.LogMessages.First(line => line.Contains("does not start"));
        Assert.Contains("ended with code 1", line);
    }

    [Fact]
    public async Task Broken_module_is_explained_in_both_languages()
    {
        using var toolbox = new ToolboxFactory(["throws"]);
        await Reads(await toolbox.CreateAdminClient("anna"), "/api/modules/admin", "ConfigureServices failed", "ConfigureServices fehlgeschlagen");
    }

    [Fact]
    public async Task Public_page_follows_the_visitor()
    {
        using var toolbox = new ToolboxFactory(["good"]) { Share = true };
        var client = toolbox.CreatePublicClient();
        await Reads(client, "/unbekannt", "<html lang=\"en\">", "<html lang=\"de\">");
        await Reads(client, "/unbekannt", "This link does not exist", "Diesen Link gibt es nicht");
    }

    [Fact]
    public async Task Agent_without_a_language_gets_English()
    {
        using var toolbox = new ToolboxFactory { Packages = ["probe"] };
        foreach (var (language, module) in new[]
        {
            ((string?)null, "Invalid arguments"),
            ("de", "Ungültige Argumente"),
        })
        {
            var http = await toolbox.CreateAgentClient("anna", "good", true, "probe");
            http.DefaultRequestHeaders.AcceptLanguage.Clear();
            if (language is not null)
                http.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
            await using var agent = await McpClient.CreateAsync(new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http),
                cancellationToken: Ct);

            // Auch bis in den Prozess eines Moduls.
            var answer = await agent.CallToolAsync("probe_add", new Dictionary<string, object?>(), cancellationToken: Ct);
            Assert.StartsWith(module, Assert.IsType<TextContentBlock>(Assert.Single(answer.Content)).Text);
        }
    }

    [Fact]
    public async Task Name_and_description_follow_the_client()
    {
        using var toolbox = new ToolboxFactory
        {
            Packages = ["probe", "alt"],
            Manifest = json =>
            {
                if (json["id"]!.GetValue<string>() == "alt")
                    return;
                json["contract"] = "1.1";
                json["name"] = "Weather";
                json["roles"] = JsonNode.Parse("""[{"id": "editor", "name": "Editor", "description": "May change it"}]""");
                json["translations"] = JsonNode.Parse(
                    """{"de": {"name": "Wetter", "roles": {"editor": {"name": "Redaktion", "description": "Darf es bearbeiten"}}}}""");
            },
        };
        var client = await toolbox.CreateAdminClient("anna");

        await Reads(client, "/api/modules", "\"Weather\"", "\"Wetter\"");
        await Reads(client, "/api/modules/admin", "May change it", "Darf es bearbeiten");
        // Mit Vertrag 1.0 läuft es weiter und zeigt seine eigenen Texte.
        Assert.Contains("\"alt\"", await client.GetStringAsync("/api/modules", Ct));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/alt/ping", Ct)).StatusCode);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Reads(HttpClient client, string url, string english, string german)
    {
        foreach (var (language, expected, other) in new[] { ("en", english, german), ("de-AT,en;q=0.5", german, english) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Accept-Language", language);
            using var response = await client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(text.Contains(expected), text);
            Assert.DoesNotContain(other, text);
        }
    }
}
