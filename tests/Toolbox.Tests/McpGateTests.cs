using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Toolbox.Tests;

/// <summary>Wer den MCP-Port überhaupt benutzen darf.</summary>
public sealed class McpGateTests : IDisposable
{
    private const string Url = "/mcp";
    private const string Stranger = "203.0.113.7";

    private readonly ToolboxFactory _factory = new(["good", "snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("::ffff:192.168.1.20", true)]
    [InlineData("10.9.8.7", true)]
    [InlineData("2001:db8:1:2::99", true)]
    [InlineData("192.168.1.21", false)]
    [InlineData("2001:db8:1:3::1", false)]
    [InlineData(Stranger, false)]
    [InlineData(null, false)]
    public async Task Only_listed_addresses_pass(string? address, bool allowed)
    {
        _factory.Settings["Mcp:AllowedNetworks:0"] = "192.168.1.20";
        _factory.Settings["Mcp:AllowedNetworks:1"] = "10.0.0.0/8";
        _factory.Settings["Mcp:AllowedNetworks:2"] = "2001:db8:1:2::/64";
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        agent.DefaultRequestHeaders.Remove(ToolboxFactory.RemoteAddressHeader);
        if (address is not null)
            agent.DefaultRequestHeaders.Add(ToolboxFactory.RemoteAddressHeader, address);

        var status = (await Call(agent)).StatusCode;

        Assert.Equal(allowed, status is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized));
        if (!allowed)
            Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    public static TheoryData<string, string, bool> ForwardingHeaders()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var known in new[] { true, false })
        {
            data.Add("X-Forwarded-For", "192.168.1.20", known);
            data.Add("X-Forwarded-Proto", "https", known);
            data.Add("X-Forwarded-Host", "x", known);
            data.Add("X-Real-IP", "192.168.1.20", known);
            data.Add("Forwarded", "for=192.168.1.20", known);
            data.Add("Via", "1.1 nginx", known);
            data.Add("CF-Connecting-IP", "192.168.1.20", known);
            data.Add("CF-Ray", "1", known);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ForwardingHeaders))]
    public async Task Forwarded_requests_are_refused(string header, string value, bool knownProxy)
    {
        if (knownProxy)
            _factory.Settings["Proxy:KnownNetworks:0"] = "192.168.1.0/24";
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        agent.DefaultRequestHeaders.Add(header, value);

        Assert.Equal(HttpStatusCode.Forbidden, (await Call(agent)).StatusCode);
    }

    [Fact]
    public async Task Forged_address_does_not_help()
    {
        var client = _factory.CreateMcpPortClient(Stranger);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", ToolboxFactory.AgentAddress);

        Assert.Equal(HttpStatusCode.Forbidden, (await Call(client)).StatusCode);
    }

    [Fact]
    public async Task Mcp_port_needs_an_agent_token()
    {
        var api = await _factory.CreateTokenClient("anna", "good");
        var session = await _factory.CreateSessionClient("anna");
        foreach (var client in new[] { api, session })
        {
            client.DefaultRequestHeaders.Add(ToolboxFactory.LocalPortHeader, $"{ToolboxFactory.McpPort}");
            client.DefaultRequestHeaders.Add(ToolboxFactory.RemoteAddressHeader, ToolboxFactory.AgentAddress);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(_factory.CreateMcpPortClient())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(session)).StatusCode);
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Call(api)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Call(api)).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/health")]
    [InlineData("/login")]
    [InlineData("/api/me")]
    [InlineData("/api/snippets")]
    [InlineData("/api/tokens")]
    [InlineData("/docs")]
    [InlineData("/api/good/ping")]
    [InlineData("/api/good/mcp")]
    [InlineData("/api/mcp")]
    [InlineData("/mcp/x")]
    [InlineData("/mcpx")]
    public async Task Only_mcp_paths_exist_on_the_mcp_port(string path)
    {
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);

        Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateMcpPortClient().GetAsync(path, Ct)).StatusCode);
    }

    /// <summary>Das Routing nimmt alle Schreibweisen an, also muss die Sperre sie auch kennen.</summary>
    [Theory]
    [InlineData("/mcp")]
    [InlineData("/MCP")]
    [InlineData("/mcp/")]
    [InlineData("/%6dcp")]
    public async Task Every_spelling_of_the_path_is_treated_alike(string path)
    {
        var body = new { jsonrpc = "2.0", id = 1, method = "tools/list" };
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await session.PostAsJsonAsync(path, body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateMcpPortClient().PostAsJsonAsync(path, body, Ct)).StatusCode);
    }

    [Fact]
    public async Task Refusals_are_logged_with_address_and_reason()
    {
        var agent = await _factory.CreateAgentClient("anna", "good", write: true);
        var token = agent.DefaultRequestHeaders.Authorization!.Parameter!;
        agent.DefaultRequestHeaders.Add("CF-Ray", "1");
        await Call(agent);
        await Call(_factory.CreateMcpPortClient(Stranger));

        var logs = _factory.LogMessages.Where(m => m.Contains("MCP-Anfrage")).ToList();
        Assert.Contains(logs, m => m.Contains(ToolboxFactory.AgentAddress) && m.Contains("CF-Ray"));
        Assert.Contains(logs, m => m.Contains(Stranger) && m.Contains("Mcp:AllowedNetworks"));
        Assert.DoesNotContain(token, string.Join('\n', _factory.LogMessages));
    }

    /// <summary>Mit "::ffff:" davor übernommen, bräche die Adresse aus dem Log den Start ab.</summary>
    [Fact]
    public async Task Logged_address_can_be_used_as_setting()
    {
        await Call(_factory.CreateMcpPortClient($"::ffff:{Stranger}"));

        Assert.Contains($" {Stranger} ", Assert.Single(_factory.LogMessages, m => m.Contains("MCP-Anfrage")));
    }

    [Theory]
    [InlineData("Mcp:AllowedNetworks:0", "abc")]
    [InlineData("Mcp:AllowedNetworks:0", "")]
    [InlineData("Mcp:AllowedNetworks:0", "0.0.0.0/0")]
    [InlineData("Mcp:AllowedNetworks:0", "::/0")]
    [InlineData("Mcp:AllowedNetworks:0", "::ffff:10.0.0.1/128")]
    [InlineData("Mcp:AllowedNetworks", "192.168.1.20")]
    [InlineData("Mcp:Port", "0")]
    [InlineData("Mcp:Port", "65536")]
    [InlineData("Mcp:Port", "abc")]
    [InlineData("Mcp:Port", "8080")]
    public void Broken_settings_stop_the_start(string key, string value)
    {
        _factory.Settings["http_ports"] = "8080";
        _factory.Settings[key] = value;

        var error = Assert.ThrowsAny<Exception>(_factory.CreateAnonymousClient);

        Assert.Contains($"\"{key}\"", error.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Page_learns_whether_mcp_is_on(bool enabled)
    {
        using var factory = new ToolboxFactory { Mcp = enabled };
        factory.Settings["Mcp:Port"] = "9000";
        var session = await factory.CreateSessionClient("anna");
        var token = await factory.CreateTokenClient("anna", "good");

        var info = await session.GetFromJsonAsync<JsonElement>("/api/tokens/agents", Ct);

        Assert.Equal((enabled, 9000), (info.GetProperty("enabled").GetBoolean(), info.GetProperty("port").GetInt32()));
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync("/api/tokens/agents", Ct)).StatusCode);
    }

    /// <summary>Mit echtem Kestrel, denn der Testserver öffnet keine Ports.</summary>
    [Theory]
    [InlineData(true, "http_ports")]
    [InlineData(false, "http_ports")]
    [InlineData(true, "urls")]
    public async Task Without_entries_the_port_stays_closed(bool enabled, string setting)
    {
        var (normal, mcp) = (FreePort(), FreePort());
        var folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        var start = new ProcessStartInfo("dotnet",
        [
            typeof(Program).Assembly.Location,
            $"--{setting}={(setting == "urls" ? $"http://127.0.0.1:{normal}" : normal)}",
            $"--Data:Directory={folder}", "--Auth:Authority=https://auth.example.com",
            "--Auth:ClientId=x", "--Auth:ClientSecret=x", $"--Mcp:Port={mcp}",
            .. enabled ? ["--Mcp:AllowedNetworks:0=192.168.1.20"] : Array.Empty<string>(),
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var name in new[] { "ASPNETCORE_URLS", "ASPNETCORE_HTTP_PORTS", "DOTNET_URLS" })
            start.Environment.Remove(name);
        using var process = Process.Start(start)!;
        try
        {
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var http = new HttpClient();
            await WaitFor(http, $"http://127.0.0.1:{normal}/health", process);

            if (!enabled)
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"http://127.0.0.1:{mcp}{Url}", Ct));
                return;
            }
            // Offen, aber 127.0.0.1 steht nicht in der Liste. Der Host-Header ändert daran nichts.
            using var forged = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{mcp}{Url}");
            forged.Headers.Host = $"127.0.0.1:{normal}";
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(forged, Ct)).StatusCode);
            using var wrongPort = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{normal}{Url}");
            wrongPort.Headers.Host = $"127.0.0.1:{mcp}";
            Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(wrongPort, Ct)).StatusCode);
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task<HttpResponseMessage> Call(HttpClient client) => client.PostAsync(
        Url, new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"), Ct);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitFor(HttpClient http, string url, Process process)
    {
        for (var i = 0; i < 300 && !process.HasExited; i++)
        {
            try
            {
                using var response = await http.GetAsync(url, Ct);
                return;
            }
            catch (HttpRequestException)
            {
                await Task.Delay(100, Ct);
            }
        }
        Assert.Fail("Der Kern ist nicht gestartet.");
    }
}
