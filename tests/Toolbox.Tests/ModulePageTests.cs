using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using PackageSource = Toolbox.Host.Packages.PackageSource;

namespace Toolbox.Tests;

/// <summary>Die Dateien der Modulseiten und die Tickets, mit denen ein iframe ohne Cookie sie bekommt.</summary>
public sealed class ModulePageTests : IDisposable
{
    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory = new() { Packages = ["neu"], Share = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
    }

    /// <summary>
    /// Lädt der Browser selbst eine Datei herunter, fehlt die Kopfzeile des Rahmens. Führte das Modul ihn dabei zu einer fremden
    /// Adresse, beendete WebKit manchmal seinen Netzwerkprozess, und Uploads in anderen Tabs brächen ab.
    /// </summary>
    [Fact]
    public async Task Browser_never_gets_a_redirect_but_a_token_does()
    {
        const string path = "/api/neu/redirect?status=302&to=https%3A%2F%2Fexample.com%2F";
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "neu");

        var refused = await session.GetAsync(path, Ct);
        var passed = await token.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Null(refused.Headers.Location);
        Assert.Contains("Das Modul wollte weiterleiten. Im Browser geht das nicht.", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal((HttpStatusCode.Found, "https://example.com/"), (passed.StatusCode, passed.Headers.Location?.AbsoluteUri));
        // Das ist keine Umleitung.
        Assert.Equal(HttpStatusCode.NotModified, (await session.GetAsync("/api/neu/redirect?status=304&to=x", Ct)).StatusCode);
    }

    private static async Task<ModulePage> Page(HttpClient session, string id = "neu")
        => (await session.GetFromJsonAsync<ModulePage>($"/api/modules/{id}/page", Ct))!;

    private async Task<(HttpClient Session, string Url)> Open()
    {
        var session = await _factory.CreateSessionClient("anna");
        return (session, (await Page(session)).Url);
    }

    private async Task<HttpStatusCode> Status(string url)
    {
        using var response = await _factory.CreateAnonymousClient().GetAsync(url, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
            Assert.Equal("", await response.Content.ReadAsStringAsync(Ct));
        return response.StatusCode;
    }

    [Fact]
    public async Task Files_come_without_a_cookie()
    {
        var session = await _factory.CreateSessionClient("anna");
        var page = await Page(session);
        Assert.Equal(("Probe", "1.0.0", "anna"), (page.Name, page.Version, page.UserName));
        Assert.Equal(await _factory.UserId("anna"), page.UserId);
        Assert.Matches("^/m-files/[A-Za-z0-9_-]+/index\\.html$", page.Url);

        var response = await _factory.CreateAnonymousClient().GetAsync(page.Url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Probe", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        // Mit Cookie, also im eigenen Tab geöffnet, verlängert es nichts.
        Assert.False((await session.GetAsync(page.Url, Ct)).Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateAnonymousClient().SendAsync(new(HttpMethod.Head, page.Url), Ct)).StatusCode);
    }

    [Fact]
    public async Task Sdk_lies_next_to_the_page()
    {
        var (_, url) = await Open();
        var root = url[..url.LastIndexOf('/')];
        var response = await _factory.CreateAnonymousClient().GetAsync($"{root}/_toolbox/v1/sdk.js", Ct);
        Assert.Equal("text/javascript; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Contains("export", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, await Status($"{root}/_toolbox/v1/sdk.d.ts"));
        Assert.Equal(HttpStatusCode.NotFound, await Status($"{root}/_toolbox/v2/sdk.js"));
        Assert.Equal(HttpStatusCode.NotFound, await Status("/m-files/x/_toolbox/v1/sdk.js"));
    }

    [Fact]
    public async Task Every_answer_has_the_strict_headers()
    {
        var (_, url) = await Open();
        var client = _factory.CreateAnonymousClient();
        var ok = await client.GetAsync(url, Ct);
        var again = new HttpRequestMessage(HttpMethod.Get, url);
        again.Headers.IfNoneMatch.Add(ok.Headers.ETag!);
        foreach (var (response, status, cache) in new[]
        {
            (ok, HttpStatusCode.OK, "max-age=28800, private"),
            (await client.SendAsync(again, Ct), HttpStatusCode.NotModified, "max-age=28800, private"),
            (await client.GetAsync(url + "x", Ct), HttpStatusCode.NotFound, "no-store"),
            (await client.GetAsync("/m-files/x/index.html", Ct), HttpStatusCode.NotFound, "no-store"),
        })
        {
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(cache, response.Headers.CacheControl!.ToString());
            Assert.Equal(
                "sandbox allow-scripts allow-downloads allow-forms; default-src 'none'; "
                + "script-src 'self' https://localhost 'wasm-unsafe-eval'; style-src 'self' https://localhost 'unsafe-inline'; "
                + "img-src 'self' https://localhost data: blob:; media-src 'self' https://localhost data: blob:; "
                + "font-src 'self' https://localhost data:; worker-src blob:; connect-src 'none'; form-action 'none'; "
                + "base-uri 'none'; frame-ancestors 'self' https://localhost",
                Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }

    [Theory]
    [InlineData("logout")]
    [InlineData("disabled")]
    [InlineData("hours")]
    public async Task Ticket_ends_with_the_session(string how)
    {
        var (session, url) = await Open();
        if (how == "logout")
            await session.PostAsync("/logout", null, Ct);
        else if (how == "disabled")
            await _factory.WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));
        else
        {
            _factory.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
            Assert.Equal(HttpStatusCode.OK, await Status(url));
            _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(HttpStatusCode.NotFound, await Status(url));
    }

    [Theory]
    [InlineData("taken")]
    [InlineData("off")]
    [InlineData("removed")]
    public async Task Ticket_ends_with_the_access(string how)
    {
        var (_, url) = await Open();
        if (how == "removed")
            _factory.Services.GetRequiredService<ModuleCatalog>().Remove("neu");
        else
            await _factory.SetModule("neu", disabled: how == "off", restricted: how == "taken");
        Assert.Equal(HttpStatusCode.NotFound, await Status(url));
    }

    [Fact]
    public async Task Ticket_ends_with_an_update()
    {
        var (session, url) = await Open();
        var package = await _factory.Services.GetRequiredService<PackageStore>()
            .PrepareAsync(TestPackages.Zip(_zips, "neu", "1.1.0"), Host.Packages.PackageOrigin.Image, NetworkReach.Anywhere, Ct);
        var installer = _factory.Services.GetRequiredService<ModuleInstaller>();
        await installer.Update(package, JobOwner.Toolbox);
        Assert.Null(installer.Job!.Error);

        // Die alte Datei liegt für "Zurück" noch da.
        Assert.Equal(HttpStatusCode.NotFound, await Status(url));
        var after = await Page(session);
        Assert.Equal("1.1.0", after.Version);
        Assert.Equal(HttpStatusCode.OK, await Status(after.Url));
    }

    [Fact]
    public async Task Changed_ticket_is_404()
    {
        var (_, url) = await Open();
        var ticket = url.Split('/')[2];
        foreach (var wrong in (string[])["x", ticket[..^1], ticket + "A", "A" + ticket[1..], ticket[..40] + (ticket[40] == 'A' ? 'B' : 'A') + ticket[41..]])
            Assert.Equal(HttpStatusCode.NotFound, await Status($"/m-files/{wrong}/index.html"));
    }

    [Fact]
    public async Task Ticket_is_only_for_its_module()
    {
        using var factory = new ToolboxFactory { Packages = ["neu", "neu2"] };
        var session = await factory.CreateSessionClient("anna");
        var folder = Path.Combine(factory.ModulesDirectory, "neu2", "packages", TestPackages.FolderName, "web");
        await File.WriteAllTextAsync(Path.Combine(folder, "nur-hier.txt"), "x", Ct);
        var (one, two) = (await Page(session), await Page(session, "neu2"));
        var client = factory.CreateAnonymousClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(two.Url.Replace("index.html", "nur-hier.txt"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(one.Url.Replace("index.html", "nur-hier.txt"), Ct)).StatusCode);
    }

    [Theory]
    [InlineData("../module.json")]
    [InlineData("%2e%2e/module.json")]
    [InlineData("..%2fmodule.json")]
    [InlineData("..%5cmodule.json")]
    [InlineData("module.json")]
    [InlineData("web/index.html")]
    [InlineData("sub")]
    [InlineData("sub/")]
    [InlineData("")]
    [InlineData("INDEX.HTML")]
    [InlineData("_toolbox/v1/")]
    public async Task Only_files_next_to_the_page(string path)
    {
        var (_, url) = await Open();
        var package = Path.Combine(_factory.ModulesDirectory, "neu", "packages", TestPackages.FolderName);
        Directory.CreateDirectory(Path.Combine(package, "web", "sub"));
        // So, wie der Server den Pfad bekäme: Ein Client löste ".." schon selbst auf.
        var context = await _factory.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Path = PathString.FromUriComponent(url.Replace("index.html", path));
        }, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task Page_needs_a_session_and_access()
    {
        const string path = "/api/modules/neu/page";
        var session = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await _factory.CreateTokenClient("anna", "neu")).GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync("/api/modules/good/page", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync("/api/modules/fehlt/page", Ct)).StatusCode);
        await _factory.SetModule("neu", restricted: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await session.GetAsync(path, Ct)).StatusCode);
        await _factory.SetModule("neu", disabled: true);
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task Page_names_the_roles_of_the_user()
    {
        using var factory = new ToolboxFactory
        {
            Packages = ["neu"],
            Manifest = json => json["roles"] = new JsonArray(new JsonObject { ["id"] = "editor", ["name"] = "Bearbeiten", ["description"] = "x" }, new JsonObject { ["id"] = "chef", ["name"] = "Chef", ["description"] = "x" }),
        };
        var session = await factory.CreateSessionClient("anna");
        var id = (await factory.UserId("anna")).ToString("D");
        await factory.WithDatabase(async db =>
        {
            db.Roles.Add(new ModuleRoleGrant { ModuleId = "neu", Role = "chef", Kind = GrantKind.User, Subject = id });
            await db.SaveChangesAsync(Ct);
        });
        Assert.Equal(["chef"], (await Page(session)).Roles);
    }

    [Fact]
    public async Task Modules_without_a_process_have_a_page_too()
    {
        using var factory = new ToolboxFactory
        {
            Packages = ["neu"], Manifest = json => { json.Remove("run"); json.Remove("dataVersion"); json.Remove("heavy"); },
        };
        var session = await factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateAnonymousClient().GetAsync((await Page(session)).Url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Public_and_agent_port_have_no_module_files()
    {
        var (_, url) = await Open();
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreatePublicClient().GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateMcpPortClient().GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Tokens_still_see_only_id_and_active()
    {
        var token = await _factory.CreateTokenClient("anna", "neu");
        foreach (var module in (await token.GetFromJsonAsync<JsonElement>("/api/modules", Ct)).EnumerateArray())
            Assert.Equal(["id", "active"], module.EnumerateObject().Select(p => p.Name));

        var modules = await (await _factory.CreateSessionClient("anna")).GetFromJsonAsync<ModuleInfo[]>("/api/modules", Ct);
        Assert.Contains(new ModuleInfo("neu", true, null, "Probe", true, "1.0.0"), modules!);
        Assert.Contains(new ModuleInfo("good", true), modules!);
    }
}
