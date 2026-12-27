using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Toolbox.Abstractions;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Was Besucher ohne Anmeldung von einem Modul im eigenen Prozess erreichen, und was nicht.</summary>
public sealed class ModulePublicTests : IDisposable
{
    private static readonly string[] Ways = ["GET /s/{key}", "POST /s/{key} 10000", "GET /von/{user}"];
    private static readonly JobOwner Anna = new("anna");

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory = new()
    {
        Share = true, Packages = ["probe"], Manifest = json => PublicPackage.Set(json, Ways),
    };
    private readonly string _sockets = ShortTemp.Create();
    private int _sender;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ModuleInstaller Installer => _factory.Services.GetRequiredService<ModuleInstaller>();

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
        Directory.Delete(_sockets, recursive: true);
    }

    [Fact]
    public async Task Only_listed_routes_answer()
    {
        var view = await View(await Send("GET", "/s/abc?x=%2F&y"));
        Assert.Equal(("GET", "/public/s/abc", "?x=%2F&y"), (view.Method, view.Path, view.Query));
        Assert.Equal("POST", (await View(await Send("POST", "/s/abc", "hallo"))).Method);
        Assert.Equal(5, (await View(await Send("POST", "/s/abc", "hallo"))).Length);

        var before = _factory.Counts.Public;
        // Das Modul meldet auch all das an, aber es steht nicht in module.json.
        foreach (var (method, path) in new[]
        {
            ("GET", "/"), ("GET", "/s"), ("GET", "/s/"), ("GET", "/s/abc/"), ("GET", "/s/abc/x"), ("GET", "/zaehler"), ("GET", "/andere"),
            ("PUT", "/s/abc"), ("DELETE", "/s/abc"), ("PATCH", "/s/abc"), ("OPTIONS", "/s/abc"), ("QUERY", "/s/abc"),
            ("GET", "/api/probe/ping"), ("GET", "/public/s/abc"), ("GET", "/_toolbox/info"),
        })
            await AssertUnknown(await Send(method, path), $"{method} {path}");
        Assert.Equal(HttpStatusCode.NotFound, (await Send("HEAD", "/s/abc")).StatusCode);
        // Auch ein zu großer Body verrät nicht, dass es den Weg mit anderer Methode gibt.
        await AssertUnknown(await Send("PUT", "/s/abc", new string('x', 20_000)));
        Assert.Equal(before, _factory.Counts.Public);
    }

    /// <summary>
    /// Mit echtem Kestrel und dem Modul im eigenen Prozess: Der Testserver zeigt dem Kern die Adresse nie so, wie sie auf der Leitung steht.
    /// </summary>
    [Fact]
    public async Task Tricky_paths_never_reach_the_module()
    {
        var modules = Path.Combine(_zips, "m");
        TestPackages.Install(modules, "probe", manifest: json => PublicPackage.Set(json, "GET /zaehler", "GET /s/{key}", "GET /{a}"), complete: true);
        var (normal, open) = (RunningHost.FreePort(), RunningHost.FreePort());
        await using var host = await RunningHost.StartAsync(normal, "http_ports",
            $"--Share:Port={open}", $"--Share:Url={ToolboxFactory.ShareUrl}", $"--Modules:Directory={modules}",
            $"--Modules:TempDirectory={_sockets}", "--Modules:Catalog=false", $"--Modules:Paths:0={_zips}/keine");
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{open}") };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/s/abc._~-Z", Ct)).StatusCode);
        Assert.Equal(1, await http.GetFromJsonAsync<int>("/zaehler", Ct));
        var expected = await RawAsync(open, "GET", "/a/b/c/d/e/f");
        Assert.StartsWith("HTTP/1.1 404 ", expected);

        foreach (var target in new[]
        {
            "/s/%2e%2e/x", "/s/%2E%2E/x/y", "/s/a%2fb", "/s/%C3%A4", "/s/a;b", "/s/a%20b", "/s/a+b", "/s/a@b", "/s/a:b", "/s/a,b",
            "/s/a\\b", "/s/%61", "/%73/a", "//s/a", "/s//a", "/s/./a", "/s/../s/a", "/s/..", "/s/.", "/s/a/", "/x/../s/a", "/s/%252e%252e",
            "/_toolbox/info", "/public/s/a", "/api/probe/ping", "http://localhost/s/a", "http://localhost/../s/a",
        })
        {
            var answer = await RawAsync(open, "GET", target);
            Assert.True(WithoutDate(answer) == WithoutDate(expected), $"{target}: {answer}");
        }
        // Das versteht schon Kestrel nicht und antwortet selbst, ohne Inhalt.
        foreach (var answer in new[] { await RawAsync(open, "GET", "/s/a%00"), await RawAsync(open, "GET", "/s/ä") })
            Assert.StartsWith("HTTP/1.1 400 ", answer);
        Assert.StartsWith("HTTP/1.1 404 ", await RawAsync(open, "OPTIONS", "*"));
        Assert.Equal(1, await http.GetFromJsonAsync<int>("/zaehler", Ct));

        // Am normalen Port gibt es davon nichts.
        Assert.DoesNotContain("HTTP/1.1 200", await RawAsync(normal, "GET", "/s/abc"));
        Assert.Equal(1, await http.GetFromJsonAsync<int>("/zaehler", Ct));
    }

    [Fact]
    public async Task The_normal_port_does_not_know_them()
    {
        var session = await _factory.CreateSessionClient("anna");
        foreach (var path in new[] { "/s/abc", "/public/s/abc", "/api/probe/s/abc", "/api/probe/public/s/abc" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync(path, Ct)).StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, (await _factory.CreateAnonymousClient().GetAsync(path, Ct)).StatusCode);
        }
        Assert.Equal(0, _factory.Counts.Public);
        using var docs = JsonDocument.Parse(await session.GetStringAsync("/openapi/v1.json", Ct));
        Assert.DoesNotContain(docs.RootElement.GetProperty("paths").EnumerateObject(), path => path.Name.StartsWith("/s/") || path.Name.StartsWith("/public"));
    }

    [Fact]
    public async Task Without_address_nothing_is_public()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Manifest = json => PublicPackage.Set(json, Ways) };
        var client = ToolboxFactory.AtPublicPort(await factory.CreateSessionClient("anna"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/s/abc", Ct)).StatusCode);
        Assert.Equal(0, factory.Counts.Public);
    }

    [Fact]
    public async Task Cookies_tokens_and_toolbox_headers_do_not_arrive()
    {
        var client = ToolboxFactory.AtPublicPort(await _factory.CreateSessionClient("anna"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/s/abc") { Content = new StringContent("x", Encoding.UTF8, "text/x-test") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "tbx_x");
        foreach (var name in new[] { "Toolbox-Secret", "Toolbox-User", "Toolbox-Caller", "toolbox-roles", "Toolbox-Blocked-Users", "X-Forwarded-For", "X-Eigenes", "Referer" })
            request.Headers.TryAddWithoutValidation(name, name == "X-Forwarded-For" ? "203.0.113.9" : "session");
        request.Headers.Add("If-None-Match", "\"alt\"");
        request.Headers.Range = new RangeHeaderValue(0, 5);
        request.Headers.UserAgent.ParseAdd("Pruefer/1.0");
        request.Headers.Accept.ParseAdd("text/plain");

        var view = await View(await client.SendAsync(request, Ct));

        Assert.Equal(
            new[]
            {
                "Accept", "Accept-Language", "Content-Length", "Content-Type", "Host", "If-None-Match", "Range", "Toolbox-Blocked-Users",
                "Toolbox-Caller", "Toolbox-Secret", "User-Agent",
            },
            view.Headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("public", "", "localhost"), (view.Headers["Toolbox-Caller"], view.Headers["Toolbox-Blocked-Users"], view.Headers["Host"]));
        Assert.NotEqual("session", view.Headers["Toolbox-Secret"]);
        Assert.Equal("text/x-test; charset=utf-8", view.Headers["Content-Type"]);
    }

    [Theory]
    [InlineData("POST", 10_000, false, HttpStatusCode.OK)]
    [InlineData("POST", 10_000, true, HttpStatusCode.OK)]
    [InlineData("POST", 10_001, false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("POST", 10_001, true, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("GET", 4097, false, HttpStatusCode.RequestEntityTooLarge)]
    public async Task The_limit_of_each_route_applies(string method, int length, bool chunked, HttpStatusCode status)
    {
        var client = _factory.CreatePublicClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/s/abc") { Content = new ByteArrayContent(new byte[length]) };
        request.Headers.TransferEncodingChunked = chunked;

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(status, response.StatusCode);
        if (status == HttpStatusCode.OK)
            Assert.Equal(length, (await View(response)).Length);
        else
            Assert.Equal(0, _factory.Counts.Public);
    }

    [Fact]
    public async Task A_blocked_owner_disappears_at_once()
    {
        await _factory.CreateSessionClient("anna");
        await _factory.CreateSessionClient("berta");
        var berta = await _factory.UserId("berta");
        Assert.Equal("da", await (await Send("GET", $"/von/{berta}")).Content.ReadAsStringAsync(Ct));
        Assert.True(_factory.ModuleIsRunning("probe"));
        var starts = _factory.ModuleStarts;

        await SetDisabled(true, "berta");
        await AssertUnknown(await Send("GET", $"/von/{berta}"));
        Assert.Equal("da", await (await Send("GET", $"/von/{await _factory.UserId("anna")}")).Content.ReadAsStringAsync(Ct));
        Assert.Equal($"{berta:D}", (await View(await Send("GET", "/s/abc"))).Headers["Toolbox-Blocked-Users"]);
        await SetDisabled(true, "anna");
        Assert.Equal(2, (await View(await Send("GET", "/s/abc"))).Headers["Toolbox-Blocked-Users"].Split(',').Length);

        await SetDisabled(false, "berta");
        Assert.Equal("da", await (await Send("GET", $"/von/{berta}")).Content.ReadAsStringAsync(Ct));
        Assert.Equal(starts, _factory.ModuleStarts);
    }

    /// <summary>Die Liste reist in einer Kopfzeile. Passte sie nicht hinein, wäre mit vielen Gesperrten alles Öffentliche weg.</summary>
    [Fact]
    public async Task Thousands_of_blocked_users_still_fit()
    {
        await _factory.CreateSessionClient("anna");
        await _factory.WithDatabase(async db =>
        {
            for (var i = 0; i < 5000; i++)
                db.Users.Add(new User { Issuer = "https://auth.example.com", Subject = $"weg{i}", Name = $"weg{i}", Disabled = true });
            await db.SaveChangesAsync(Ct);
        });
        Assert.Equal(5000, (await View(await Send("GET", "/s/abc"))).Headers["Toolbox-Blocked-Users"].Split(',').Length);
    }

    [Theory]
    [InlineData("absturz")]
    [InlineData("wartet")]
    [InlineData("start")]
    public async Task Crash_timeout_and_failed_start_show_a_page_without_the_module(string what)
    {
        var client = _factory.CreatePublicClient();
        if (what == "start")
        {
            await _factory.Services.GetRequiredService<ModuleProcesses>().StopAsync("probe", Ct);
            _factory.ReplaceProcess = (launch, output) => new FakeLauncher { Behaviors = [Behavior.ExitsAtOnce] }.Start(launch, output);
        }
        var sending = client.GetAsync($"/s/{(what == "start" ? "abc" : what)}", Ct);
        if (what == "wartet")
        {
            for (var i = 0; i < 1000 && _factory.Counts.Waiting == 0; i++)
                await Task.Delay(10, Ct);
            _factory.Clock.Advance(TimeSpan.FromSeconds(29));
            await Task.Delay(100, Ct);
            Assert.False(sending.IsCompleted);
            _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        var response = await sending;

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Contains("Das ist gerade nicht erreichbar.", text);
        Assert.DoesNotContain("probe", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("toolbox", text, StringComparison.OrdinalIgnoreCase);
        AssertHeaders(response);
    }

    [Theory]
    [InlineData("fehlt")]
    [InlineData("falsch")]
    [InlineData("abgeschaltet")]
    [InlineData("entfernt")]
    public async Task Switched_off_removed_and_unknown_look_the_same(string what)
    {
        var admin = await _factory.CreateAdminClient("anna");
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/s/abc")).StatusCode);
        if (what == "abgeschaltet")
            (await admin.PutAsJsonAsync("/api/modules/probe/access", new { enabled = false, everyone = true, users = Array.Empty<Guid>(), groups = Array.Empty<string>() }, Ct)).EnsureSuccessStatusCode();
        if (what == "entfernt")
            await Done(Installer.Remove("probe", deleteData: false, Anna));
        var before = _factory.Counts.Public;

        await AssertUnknown(await Send("GET", what is "fehlt" or "falsch" ? $"/s/{what}" : "/s/abc"), what);

        if (what is "fehlt" or "falsch")
            return;
        // Auch die Größe verrät nichts.
        foreach (var length in new[] { 1, 5000, 10_001 })
        {
            var (hidden, unknown) = (await Send("POST", "/s/abc", new string('x', length)), await Send("POST", "/unbekannt", new string('x', length)));
            Assert.Equal((unknown.StatusCode, await unknown.Content.ReadAsStringAsync(Ct)), (hidden.StatusCode, await hidden.Content.ReadAsStringAsync(Ct)));
        }
        Assert.Equal(before, _factory.Counts.Public);
    }

    [Fact]
    public async Task Core_headers_win()
    {
        var response = await Send("GET", "/s/kopf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertHeaders(response);
        Assert.Equal("\"abc\"", response.Headers.ETag?.Tag);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.False(response.Headers.Contains("X-Accel-Redirect"));
    }

    /// <summary>Das braucht ein Kurzlink. Was der Rahmen von Modulseiten verbietet, gilt hier nicht, auch nicht auf Wunsch des Besuchers.</summary>
    [Fact]
    public async Task Module_may_redirect()
    {
        var client = _factory.CreatePublicClient();
        client.DefaultRequestHeaders.Add("Toolbox-Page", Guid.Empty.ToString());

        var response = await client.GetAsync("/s/ziel", Ct);

        Assert.Equal((HttpStatusCode.Redirect, "https://example.com/weit?a=b"), (response.StatusCode, response.Headers.Location?.OriginalString));
    }

    [Fact]
    public async Task The_second_module_with_the_same_way_is_refused()
    {
        await Send("GET", "/s/abc");

        await Install("neu", "1.0.0", "GET /neu", "POST /s/{andere}");
        Assert.Equal("Die öffentliche Adresse \"/s/{}\" gehört schon dem Modul \"probe\".", Installer.Job!.Error?.ToString());
        await AssertUnknown(await Send("GET", "/neu"));
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/s/abc")).StatusCode);

        // Nur beinahe gleich ist erlaubt.
        await Install("anders", "1.0.0", "GET /s", "GET /{key}");
        Assert.Null(Installer.Job!.Error);
        await Done(Installer.Remove("anders", deleteData: true, Anna));

        await Done(Installer.Remove("probe", deleteData: false, Anna));
        await Install("neu", "1.0.0", "GET /neu", "POST /s/{andere}");
        Assert.Null(Installer.Job!.Error);
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/neu")).StatusCode);
    }

    /// <summary>Was ein Modul im Kern anmeldet, gehört ihm genauso.</summary>
    [Fact]
    public async Task A_way_of_a_module_in_the_core_is_taken_too()
    {
        using var factory = new ToolboxFactory(["offen"])
        {
            Share = true, Packages = ["probe"], Manifest = json => PublicPackage.Set(json, "GET /offen/{key}", "GET /offen"),
        };
        var client = factory.CreatePublicClient();
        Assert.Equal("offen", await client.GetStringAsync("/offen", Ct));
        var entry = factory.Services.GetRequiredService<ModuleCatalog>().Find("probe")!;
        Assert.False(entry.IsActive);
        Assert.Contains("\"offen\"", entry.Error?.ToString());
    }

    [Fact]
    public async Task Routes_change_with_an_update()
    {
        await Send("GET", "/s/abc");

        await Update("1.1.0", "GET /neu", "POST /s/{key}");

        Assert.Equal("1.1.0", await (await Send("GET", "/neu")).Content.ReadAsStringAsync(Ct));
        await AssertUnknown(await Send("GET", "/s/abc"));
        await AssertUnknown(await Send("GET", "/von/" + Guid.Empty));
        // Auch die Grenze ist die neue.
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send("POST", "/s/abc", new string('x', 4097))).StatusCode);

        await Done(Installer.GoBack("probe", Anna));
        await AssertUnknown(await Send("GET", "/neu"));
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/s/abc")).StatusCode);
    }

    /// <summary>Wer beim Update wartet, hat den Weg der alten Version gefunden, trifft aber die neue.</summary>
    [Fact]
    public async Task A_waiting_visitor_does_not_reach_a_dropped_way()
    {
        await Send("GET", "/s/abc");
        var before = _factory.Counts.Public;
        var starting = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        Installer.AfterStep = step =>
        {
            if (step != "tried")
                return;
            starting.SetResult();
            go.Task.Wait(TimeSpan.FromSeconds(30));
        };
        var update = Update("1.1.0", "GET /neu");
        await starting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var waiting = Send("GET", "/s/abc");
        await Task.Delay(200, Ct);
        Assert.False(waiting.IsCompleted);
        go.SetResult();
        await update;

        await AssertUnknown(await waiting);
        Assert.Equal(before, _factory.Counts.Public);
    }

    [Fact]
    public async Task Only_a_session_may_publish()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "probe");
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: true);

        var allowed = await session.PostAsync("/api/probe/public-allow", null, Ct);
        var refused = await token.PostAsync("/api/probe/public-allow", null, Ct);
        var refusedAgent = await agent.CallToolAsync("probe_publish", cancellationToken: Ct);

        const string reason = "Ohne Login erreichbar machen geht nur auf der Webseite.";
        Assert.Equal(ToolboxFactory.ShareUrl, await allowed.Content.ReadAsStringAsync(Ct));
        Assert.Equal((HttpStatusCode.Forbidden, reason), (refused.StatusCode, await Detail(refused)));
        Assert.True(refusedAgent.IsError);
        Assert.Equal(reason, Assert.IsType<TextContentBlock>(Assert.Single(refusedAgent.Content)).Text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Without_address_or_right_nothing_can_be_published(bool share, bool right)
    {
        using var factory = new ToolboxFactory
        {
            Share = share, Packages = ["probe"], Manifest = json =>
            {
                if (right)
                    PublicPackage.Set(json, Ways);
            },
        };
        var response = await (await factory.CreateSessionClient("anna")).PostAsync("/api/probe/public-allow", null, Ct);
        Assert.Equal((HttpStatusCode.Conflict, "Dafür fehlt die Einstellung Share__Url."), (response.StatusCode, await Detail(response)));
    }

    private Task Install(string id, string version, params string[] ways) => Run(id, version, ways,
        package => Installer.Install(package, new ModuleRules(true, true, [], []), Anna));

    private async Task Update(string version, params string[] ways)
    {
        await Run("probe", version, ways, package => Installer.Update(package, Anna));
        Assert.Null(Installer.Job!.Error);
    }

    private async Task Run(string id, string version, string[] ways, Func<PreparedPackage, Task> start)
        => await start(await _factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_zips, id, version, manifest: json => PublicPackage.Set(json, ways)),
            PackageOrigin.Image, NetworkReach.Anywhere, Ct)).WaitAsync(TimeSpan.FromSeconds(30), Ct);

    private async Task Done(Task job)
    {
        await job.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Null(Installer.Job!.Error);
    }

    private async Task<HttpResponseMessage> Send(string method, string path, string? body = null)
    {
        // Jedes Mal ein anderer Absender, sonst antwortet bald nur noch die Grenze.
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, $"203.0.113.{++_sender}");
        if (body is not null)
            request.Content = new StringContent(body);
        return await _factory.CreatePublicClient().SendAsync(request, Ct);
    }

    private static async Task<PublicView> View(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PublicView>(Ct))!;
    }

    /// <summary>Byte für Byte wie bei einer Adresse, die es nie gab.</summary>
    private async Task AssertUnknown(HttpResponseMessage response, string? what = null)
    {
        var unknown = await Send("GET", "/unbekannt/ganz/und/gar");
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{what}: {response.StatusCode}");
        Assert.Equal(await Lines(unknown), await Lines(response));
        AssertHeaders(response);

        static async Task<string> Lines(HttpResponseMessage response) => string.Join('\n',
            [.. response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(',', h.Value)}").Order(), await response.Content.ReadAsStringAsync(Ct)]);
    }

    private static void AssertHeaders(HttpResponseMessage response)
    {
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        Assert.Equal("noindex", Assert.Single(response.Headers.GetValues("X-Robots-Tag")));
        Assert.StartsWith("default-src 'none'; script-src 'self';", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    private static string WithoutDate(string answer) => string.Join('\n', answer.Split('\n').Where(line => !line.StartsWith("Date:")));

    private static async Task<string> RawAsync(int port, string method, string target)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port, Ct);
        await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes($"{method} {target} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"), Ct);
        return await new StreamReader(tcp.GetStream()).ReadToEndAsync(Ct);
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    private Task SetDisabled(bool disabled, string name) => _factory.WithDatabase(
        db => db.Users.Where(user => user.Name == name).ExecuteUpdateAsync(set => set.SetProperty(user => user.Disabled, disabled), Ct));
}
