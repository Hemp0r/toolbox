using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Web;
using Toolbox.Client;

namespace Toolbox.Web.Tests;

/// <summary>Die Toolbox, soweit die Webseite sie benutzt.</summary>
internal sealed class FakeApi(TimeProvider time) : HttpMessageHandler
{
    public const string Secret = "tbx_test-token";

    public List<TokenInfo> Tokens { get; } = [];

    /// <summary>Fertige und angefangene, neueste zuerst.</summary>
    public List<StoredFile> Files { get; } = [];

    /// <summary>Methode, Pfad und Inhalt jeder Anfrage.</summary>
    public List<string> Requests { get; } = [];

    public bool SessionEnded { get; set; }

    public ModuleInfo Module { get; set; } = new("snippets", true, HasPage: true);

    public List<ModuleInfo> OtherModules { get; } = [];

    /// <summary>Die Webseiten von Modulen. Fehlt eine, antwortet die Toolbox mit <see cref="NoPage"/>.</summary>
    public Dictionary<string, ModulePage> ModulePages { get; } = [];

    public HttpStatusCode NoPage { get; set; } = HttpStatusCode.NotFound;

    public McpInfo Mcp { get; set; } = new(true, 8081);

    /// <summary>Damit antwortet jede schreibende Anfrage.</summary>
    public (HttpStatusCode Status, string Detail)? WriteError { get; set; }

    /// <summary>Damit antwortet jede Anfrage.</summary>
    public (HttpStatusCode Status, string Detail)? Fails { get; set; }

    /// <summary>Was die Antwort auf eine Anfrage ("PATCH /api/…") noch aufhält. Ausgeführt ist sie da schon.</summary>
    public Func<string, Task> Delay { get; set; } = _ => Task.CompletedTask;

    /// <summary>So viel geht die Uhr des Servers gegenüber der des Browsers vor.</summary>
    public TimeSpan ClockOffset { get; set; }

    public Me User { get; set; } = new(Guid.NewGuid(), "anna");

    /// <summary>Nur für Admins und in der Einrichtung.</summary>
    public ModuleOverview Overview { get; set; } = new(
        [], [], [], GroupsEnabled: true, "1.0", new(true, true, true), AllowUpload: false, [], [], Job: null,
        new(AllowCommunity: true, [new(null, false, "Katalog der Toolbox", null, null, [], [])], [], null, null));

    /// <summary>Was die Prüfung eines hochgeladenen Pakets ergibt.</summary>
    public PackagePreview? Checked { get; set; }

    /// <summary>Was sich ändert, wenn die Seite nach Updates sucht.</summary>
    public Func<CatalogView, CatalogView> OnRefresh { get; set; } = catalog => catalog;

    /// <summary>Was sich ändert, wenn die Seite ein Paket ansehen will.</summary>
    public Func<CatalogView, CatalogView> OnLoad { get; set; } = catalog => catalog;

    /// <summary>Was der Server beim Abbrechen tut.</summary>
    public Func<CatalogView, CatalogView> OnDrop { get; set; } = catalog => catalog with { Load = null };

    /// <summary>Was der Server unter einer eingetragenen Adresse findet.</summary>
    public Func<string, SourceView> OnAdd { get; set; } = address => new(address, false, address[8..], null, null, [], []);

    /// <summary>So viele Bytes des Pakets sind da.</summary>
    public long PackageReceived { get; set; }

    public List<string> Output { get; } = [];

    private DateTimeOffset Now => time.GetUtcNow() + ClockOffset;

    public StoredFile AddFile(string name, long size, TimeSpan age = default)
    {
        var file = new StoredFile(Guid.NewGuid(), name, size, size, Now - age, Now - age + TimeSpan.FromDays(7));
        Files.Add(file);
        return file;
    }

    /// <summary>Was ein hochgeladener Teil auf dem Server ändert.</summary>
    public void Receive(Guid id, long received)
    {
        var index = Files.FindIndex(f => f.Id == id);
        Files[index] = Files[index] with { Received = received };
    }

    public TokenInfo AddToken(string name, TimeSpan left, TokenAccess access = TokenAccess.Api)
    {
        var token = new TokenInfo(
            Guid.NewGuid(), name, ["snippets"], Now.AddDays(-1), Now + left, access);
        Tokens.Add(token);
        return token;
    }

    private HttpResponseMessage ChangeCatalog(Func<CatalogView, CatalogView> change, HttpStatusCode status = HttpStatusCode.NoContent)
    {
        Overview = Overview with { Catalog = change(Overview.Catalog) };
        return new HttpResponseMessage(status);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content switch
        {
            null => "",
            ReadOnlyMemoryContent part => $"{(await part.ReadAsByteArrayAsync(ct)).Length} Bytes",
            var content => await content.ReadAsStringAsync(ct),
        };
        var line = $"{request.Method} {request.RequestUri!.PathAndQuery} {body}".TrimEnd();
        Requests.Add(line);
        var response = Answer(request, body);
        await Delay(line);
        return response;
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, string body)
    {
        if (SessionEnded)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (Fails is { } failure)
            return Problem(failure.Status, failure.Detail);
        if (request.Method != HttpMethod.Get && WriteError is { } error)
            return Problem(error.Status, error.Detail);

        var parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        if (parts is ["api", "dateien", ..] && OtherModules.Find(m => m.Id == "dateien") is { Active: false })
            return Problem(HttpStatusCode.NotFound);
        var id = parts is ["api", _, _, ..] && Guid.TryParse(parts[2], out var parsed) ? parsed : Guid.Empty;
        return (request.Method.Method, parts) switch
        {
            ("POST", ["logout"]) => new HttpResponseMessage(HttpStatusCode.NoContent),
            ("GET", ["api", "me"]) => Json(User),
            ("GET", ["api", "modules"]) => Json(OtherModules.Prepend(Module)),
            ("GET", ["api", "modules", "admin"]) => User.Admin || User.Setup ? Json(Overview) : Problem(HttpStatusCode.Forbidden),
            ("GET", ["api", "modules", var module, "page"])
                => ModulePages.TryGetValue(module, out var page) ? Json(page) : Problem(NoPage),
            ("POST", ["api", "modules", "setup"]) => CompleteSetup(),
            ("POST", ["api", "modules", "catalog", "refresh"]) => ChangeCatalog(OnRefresh),
            ("POST", ["api", "modules", "catalog", "load"]) => ChangeCatalog(OnLoad, HttpStatusCode.Accepted),
            ("DELETE", ["api", "modules", "catalog", "load"]) => ChangeCatalog(OnDrop),
            ("POST", ["api", "modules", "catalog", "sources"]) => AddSource(body),
            ("POST", ["api", "modules", "catalog", "sources", "remove"]) => RemoveSource(body),
            ("PUT", ["api", "modules", var module, "access"]) => SetRules(module, body),
            ("POST", ["api", "modules", "uploads"]) => Json(new CreatedPackageUpload(PackageId), HttpStatusCode.Created),
            ("PUT", ["api", "modules", "uploads", _]) => ReceivePackage(request, body),
            ("POST", ["api", "modules", "uploads", _, "check"]) => Json(Checked!),
            ("DELETE", ["api", "modules", "uploads", _]) => new HttpResponseMessage(HttpStatusCode.NoContent),
            ("DELETE", ["api", "modules", _, "data"]) => new HttpResponseMessage(HttpStatusCode.NoContent),
            ("GET", ["api", "modules", _, "output"]) => Json(Output),
            ("POST", ["api", "modules", _, "install" or "update" or "back" or "remove"])
                => new HttpResponseMessage(HttpStatusCode.Accepted),
            ("GET", ["api", "dateien"]) => Json(new StoredFiles(
                [.. Files.Where(f => f.Received == f.Size)], Files.Sum(f => f.Size), 10L << 30, 1L << 30, 7)),
            ("POST", ["api", "dateien"]) => CreateFile(JsonDocument.Parse(body).RootElement),
            ("GET", ["api", "dateien", _]) => Files.Find(f => f.Id == id) is { } file
                ? Json(file)
                : Problem(HttpStatusCode.NotFound),
            ("DELETE", ["api", "dateien", _]) => Deleted(Files.RemoveAll(f => f.Id == id)),
            ("POST", ["api", "connect"]) => Json(new { code = "einmal-code" }),
            ("GET", ["api", "tokens", "agents"]) => Json(Mcp),
            ("GET", ["api", "tokens"]) => Json(Tokens),
            ("POST", ["api", "tokens"]) => CreateToken(JsonDocument.Parse(body).RootElement),
            ("DELETE", ["api", "tokens", _]) => Deleted(Tokens.RemoveAll(t => t.Id == id)),
            _ => throw new InvalidOperationException(Requests[^1]),
        };
    }

    public static readonly Guid PackageId = Guid.Parse("0190a000-0000-7000-8000-0000000000ff");

    private HttpResponseMessage AddSource(string body)
    {
        var source = OnAdd(AddressIn(body));
        ChangeCatalog(catalog => catalog with { Sources = [.. catalog.Sources, source] });
        return Json(source);
    }

    private HttpResponseMessage RemoveSource(string body)
        => ChangeCatalog(catalog => catalog with { Sources = [.. catalog.Sources.Where(source => source.Address != AddressIn(body))] });

    private static string AddressIn(string body) => JsonDocument.Parse(body).RootElement.GetProperty("address").GetString()!;

    private HttpResponseMessage SetRules(string id, string body)
    {
        var rules = JsonSerializer.Deserialize<ModuleRules>(body, JsonSerializerOptions.Web)!;
        Overview = Overview with
        {
            Modules =
            [
                .. Overview.Modules.Select(module => module.Id == id
                    ? module with { Rules = rules with { Roles = rules.Roles ?? module.Rules.Roles } } : module),
            ],
        };
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ReceivePackage(HttpRequestMessage request, string body)
    {
        var offset = long.Parse(HttpUtility.ParseQueryString(request.RequestUri!.Query)["offset"]!);
        if (offset != PackageReceived)
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    $$"""{"detail":"Falsche Stelle.","offset":{{PackageReceived}}}""", Encoding.UTF8, "application/problem+json"),
            };
        PackageReceived += long.Parse(body.Split(' ')[0]);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage CompleteSetup()
    {
        User = User with { Admin = true, Setup = false };
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage CreateFile(JsonElement request)
    {
        var file = AddFile(request.GetProperty("name").GetString()!, request.GetProperty("size").GetInt64());
        Files.Remove(file);
        Files.Insert(0, file with { Received = 0 });
        return Json(Files[0], HttpStatusCode.Created);
    }

    private HttpResponseMessage CreateToken(JsonElement request)
    {
        var token = AddToken(
            request.GetProperty("name").GetString()!,
            TimeSpan.FromDays(request.GetProperty("expiresInDays").GetInt32()));
        return Json(new { token.Id, Token = Secret, token.ExpiresAt }, HttpStatusCode.Created);
    }

    private static HttpResponseMessage Deleted(int count)
        => count > 0 ? new HttpResponseMessage(HttpStatusCode.NoContent) : Problem(HttpStatusCode.NotFound);

    private static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = JsonContent.Create(value, options: JsonSerializerOptions.Web) };

    private static HttpResponseMessage Problem(HttpStatusCode status, string? detail = null) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { title = "Error", detail }), Encoding.UTF8, "application/problem+json"),
    };
}
