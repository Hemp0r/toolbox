using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Toolbox.Tests;

/// <summary>QR-Codes über die API und so, wie ein Agent sie bekommt. Gelesen werden sie mit anderem Code, siehe <see cref="QrReader"/>.</summary>
public sealed class GeneratorenTests : IDisposable
{
    private const string TooLong = "Das ist zu viel für einen QR-Code. Kürze den Text.";
    private const string UnknownKind = "Als Art gibt es address, wifi, contact und text.";

    private readonly ToolboxFactory _factory = new(["generatoren"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Was hineingeht und was im Code stehen muss.</summary>
    public static TheoryData<string, string> Kinds => new()
    {
        { """{"kind":"address","address":" nas.local:8080 "}""", "https://nas.local:8080" },
        { """{"kind":"address","address":"example.com/grüße"}""", "https://example.com/grüße" },
        { """{"kind":"wifi","network":"a;b:c\\d\"e","password":"x;y:z\\\"","hidden":true}""", """WIFI:T:WPA;S:a\;b\:c\\d\"e;P:x\;y\:z\\\";H:true;;""" },
        { """{"kind":"wifi","network":"Büro","password":" Geheim§§§ "}""", "WIFI:T:WPA;S:Büro;P: Geheim§§§ ;;" },
        // Ein getipptes Passwort zählt bei einem offenen Netz nicht.
        { """{"kind":"wifi","network":"Gast","password":"geheim","open":true}""", "WIFI:T:nopass;S:Gast;;" },
        { """{"kind":"contact","name":"Ada"}""", "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Ada;;;;\r\nFN:Ada\r\nEND:VCARD\r\n" },
        {
            """{"kind":"contact","name":"Jörg","phone":"+49 123","email":"j@example.com","company":"GRÖßE"}""",
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Jörg;;;;\r\nFN:Jörg\r\nTEL:+49 123\r\nEMAIL:j@example.com\r\nORG:GRÖßE\r\nEND:VCARD\r\n"
        },
        { """{"kind":"text","text":" ÄÖÜ 🎄\nzwei "}""", " ÄÖÜ 🎄\nzwei " },
        // Felder einer anderen Art stören nicht.
        { """{"kind":"text","text":"Hallo","address":"example.com","name":"Ada"}""", "Hallo" },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Svg_and_png_can_be_read_again(string request, string content)
    {
        var answer = await Created(await Post(request));

        Assert.Equal(["content", "png", "svg"], answer.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(content, answer.GetProperty("content").GetString());
        Assert.Equal(content, QrReader.Read(answer.GetProperty("png").GetBytesFromBase64()));
        Assert.Equal(content, QrReader.Read(Encoding.UTF8.GetBytes(answer.GetProperty("svg").GetString()!)));
    }

    public static TheoryData<string, string> Refused => new()
    {
        { """{"kind":"address"}""", "Gib eine Adresse ein." },
        { """{"kind":"address","address":"  "}""", "Gib eine Adresse ein." },
        { """{"kind":"wifi","password":"geheim"}""", "Gib den Namen des WLANs ein." },
        { """{"kind":"wifi","network":"Heim"}""", "Gib das Passwort ein. Hat das WLAN keins, wähle „Keine“." },
        { """{"kind":"wifi","network":"Heim","password":""}""", "Gib das Passwort ein. Hat das WLAN keins, wähle „Keine“." },
        { """{"kind":"contact","company":"Rechner"}""", "Gib einen Namen ein." },
        { """{"kind":"text","text":" \n"}""", "Gib einen Text ein." },
        { """{"kind":"bild","text":"Hallo"}""", UnknownKind },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Missing_input_is_named(string request, string detail)
    {
        await RefusedWith(detail, await Post(request));
        Assert.Equal(detail, await ToolError(request));
    }

    /// <summary>Beim Werkzeug steht die Art schon im Schema.</summary>
    [Fact]
    public async Task Missing_kind_is_named() => await RefusedWith(UnknownKind, await Post("""{"text":"Hallo"}"""));

    /// <summary>5596 Ziffern passen in den größten Code.</summary>
    [Fact]
    public async Task Too_much_text_is_refused()
    {
        var most = new string('7', 5596);
        Assert.Equal(most, QrReader.Read((await Created(await Post(Text(most)))).GetProperty("png").GetBytesFromBase64()));

        await RefusedWith(TooLong, await Post(Text(most + "7")));
        await RefusedWith(TooLong, await Post(Text(new string('ä', 5000))));
        await RefusedWith(TooLong, await Post(JsonSerializer.Serialize(new { kind = "contact", name = "Ada", company = new string(',', 3000) })));
        Assert.Equal(TooLong, await ToolError(Text(new string('ä', 5000))));
        await RefusedWith(TooLong, await Post(Text(new string('a', 25_000_000))));

        static string Text(string text) => JsonSerializer.Serialize(new { kind = "text", text });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2300)]
    public async Task Png_is_at_least_1000_pixels_wide(int length)
    {
        var answer = await Created(await Post(JsonSerializer.Serialize(new { kind = "text", text = new string('a', length) })));

        var png = answer.GetProperty("png").GetBytesFromBase64();
        Assert.Equal("\u0089PNG", Encoding.Latin1.GetString(png, 0, 4));
        // Breite und Höhe stehen am Anfang jeder PNG-Datei.
        Assert.InRange(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), 1000, 2000);
    }

    /// <summary>Ohne vier leere Felder ringsum finden manche Kameras den Code nicht, und auf dunklem Grund braucht er Weiß darunter.</summary>
    [Fact]
    public async Task Svg_is_black_on_white_with_a_border()
    {
        var answer = await Created(await Post("""{"kind":"address","address":"a.de"}"""));

        var svg = XDocument.Parse(answer.GetProperty("svg").GetString()!).Root!;
        var code = Generatoren.QrContent.Encode("https://a.de");
        Assert.Equal($"0 0 {code.Size + 8} {code.Size + 8}", svg.Attribute("viewBox")!.Value);
        Assert.Equal("#FFFFFF", svg.Elements().Single(e => e.Name.LocalName == "rect").Attribute("fill")!.Value, ignoreCase: true);
        var path = svg.Elements().Single(e => e.Name.LocalName == "path");
        Assert.Equal((code.ToGraphicsPath(4), "#000000"), (path.Attribute("d")!.Value, path.Attribute("fill")!.Value.ToLowerInvariant()));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task The_tool_and_the_page_give_the_same_code(string request, string content)
    {
        var page = await Created(await Post(request));
        await using var agent = await Agent();

        var svg = Json(await Call(agent, request));
        var png = Json(await Call(agent, request, "png"));

        Assert.Equal((content, page.GetProperty("svg").GetString()), (svg.GetProperty("content").GetString(), svg.GetProperty("svg").GetString()));
        Assert.Equal((content, page.GetProperty("png").GetString()), (png.GetProperty("content").GetString(), png.GetProperty("png").GetString()));
        // Nur, was gefragt war: Beides zusammen kostete den Agenten unnötig viel.
        Assert.False(svg.TryGetProperty("png", out _) || png.TryGetProperty("svg", out _));
    }

    [Fact]
    public async Task The_tool_only_reads_and_describes_its_input()
    {
        await using var agent = await Agent();

        var tool = Assert.Single(await agent.ListToolsAsync(cancellationToken: Ct)).ProtocolTool;

        Assert.Equal(("generatoren_qr", true), (tool.Name, tool.Annotations!.ReadOnlyHint));
        Assert.Equal(["kind"], tool.InputSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(["address", "company", "email", "format", "hidden", "kind", "name", "network", "open", "password", "phone", "text"],
            tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.All(tool.InputSchema.GetProperty("properties").EnumerateObject(), p => Assert.NotEmpty(p.Value.GetProperty("description").GetString()!));
        Assert.Equal("Als Format gibt es svg und png.", await ToolError("""{"kind":"text","text":"Hallo"}""", "gif"));
    }

    [Fact]
    public async Task Without_a_session_there_is_no_code()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().PostAsync(
            "/api/generatoren/qr", Body("""{"kind":"text","text":"Hallo"}"""), Ct)).StatusCode);

    /// <summary>Auch nicht bei Fehlern: Darin stehen WLAN-Passwörter.</summary>
    [Fact]
    public async Task No_content_reaches_the_log()
    {
        var logs = new ModuleLogs();
        _factory.ReplaceModuleServices = services => services.AddSingleton<ILoggerProvider>(logs);
        string[] requests =
        [
            """{"kind":"wifi","network":"Netzgeheim","password":"Passwortgeheim"}""",
            """{"kind":"wifi","password":"Passwortgeheim"}""",
            """{"kind":"Artgeheim"}""",
            """{"kind":{"Artgeheim":1}}""",
            """{"kind":"text","text":"Textgeheim\ud800"}""",
            """{"kind":"wifi","hidden":"Hakengeheim"}""",
            """{"kind":"text","text":"Textgeheim""",
            JsonSerializer.Serialize(new { kind = "text", text = string.Concat(Enumerable.Repeat("Textgeheim", 500)) }),
            JsonSerializer.Serialize(new { kind = "text", text = string.Concat(Enumerable.Repeat("Textgeheim", 1000)) }),
        ];
        var statuses = new List<HttpStatusCode>();
        foreach (var request in requests)
        {
            var response = await Post(request);
            statuses.Add(response.StatusCode);
            if (!response.IsSuccessStatusCode)
                Assert.DoesNotContain("geheim", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal([HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.BadRequest, requests.Length - 1)], statuses);
        await using var agent = await Agent();
        foreach (var request in (string[])[requests[0], requests[1], requests[2], requests[7]])
            await Call(agent, request);
        await Call(agent, requests[0], "Formatgeheim");

        // Beide Programme: Der Kern leitet weiter, das Modul rechnet. Die falschen Werkzeugaufrufe meldet es.
        await Call(agent, """{"kind":"wifi","hidden":"Hakengeheim"}""");
        Assert.NotEmpty(_factory.LogMessages);
        Assert.Contains(logs.Messages, message => message.Contains("generatoren_qr"));
        Assert.DoesNotContain(_factory.LogMessages.Concat(logs.Messages), message => message.Contains("geheim", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HttpResponseMessage> Post(string request)
        => await (await _factory.CreateSessionClient("anna")).PostAsync("/api/generatoren/qr", Body(request), Ct);

    private static StringContent Body(string request) => new(request, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> Created(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task RefusedWith(string detail, HttpResponseMessage response)
    {
        Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
        Assert.Equal(detail, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
    }

    private Task<McpClient> Agent() => _factory.CreateMcpClient("anna", "generatoren", write: false);

    private static async Task<CallToolResult> Call(McpClient agent, string request, string? format = null)
    {
        var arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(request)!;
        if (format is not null)
            arguments["format"] = format;
        return await agent.CallToolAsync("generatoren_qr", arguments, cancellationToken: Ct);
    }

    private static string TextOf(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static JsonElement Json(CallToolResult result)
    {
        Assert.False(result.IsError ?? false, TextOf(result));
        return JsonElement.Parse(TextOf(result));
    }

    private async Task<string> ToolError(string request, string? format = null)
    {
        await using var agent = await Agent();
        var result = await Call(agent, request, format);
        Assert.True(result.IsError);
        return TextOf(result);
    }

    /// <summary>Was das Modul selbst ausgibt. Der Kern schreibt es in sein Log.</summary>
    private sealed class ModuleLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
