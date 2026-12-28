using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Ein Modul im eigenen Prozess, aus Sicht der Nutzer durch den ganzen Kern.</summary>
public sealed class PackageModuleTests : IDisposable
{
    private readonly ToolboxFactory _factory = new() { Packages = ["probe"] };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Snippets_runs_in_its_own_process()
    {
        using var factory = new ToolboxFactory(["snippets"]) { RealProcesses = true };
        var client = await factory.CreateTokenClient("anna", "snippets");
        var text = "\uFEFFGrüße 👋\r\nvor\0nach"u8.ToArray();

        var created = await client.PostAsync("/api/snippets", new ByteArrayContent(text)
        {
            Headers = { ContentType = new("text/plain") },
        }, Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(text, await client.GetByteArrayAsync("/api/snippets/latest/raw", Ct));
        Assert.True(factory.ModuleIsRunning("snippets"));
        Assert.True(File.Exists(Path.Combine(factory.ModulesDirectory, "snippets", "data", "module.db")));
        Assert.Empty(await TestToolbox.Query(Path.Combine(factory.DataDirectory, "toolbox.db"),
            "SELECT name FROM sqlite_master WHERE name LIKE 'snippets%'"));
    }

    /// <summary>Ein Paket für alle Architekturen im Katalog. Mit den Bibliotheken für Windows, macOS und Telefone wäre es siebenmal so groß.</summary>
    [Fact]
    public void Package_contains_only_linux_libraries()
    {
        var built = Path.Combine(AppContext.BaseDirectory, "package-modules", "snippets");
        var expected = Directory.GetFiles(built, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(built, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith("runtimes/", StringComparison.Ordinal))
            .Append("runtimes/linux-arm64/native/libe_sqlite3.so")
            .Append("runtimes/linux-x64/native/libe_sqlite3.so");

        using var package = ZipFile.OpenRead(Path.Combine(AppContext.BaseDirectory, "packed", "snippets-1.2.0.zip"));

        Assert.Equal(expected.Order(StringComparer.Ordinal),
            package.Entries.Select(entry => entry.FullName).Where(name => !name.EndsWith('/')).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("frei", 200, 200)]
    [InlineData("kein Zugriff", 403, 403)]
    [InlineData("abgeschaltet", 404, 404)]
    [InlineData("ohne Anmeldung", 401, 401)]
    [InlineData("anderes Token", 200, 403)]
    public async Task Rights_apply_like_for_core_modules(string state, int withSession, int withToken)
    {
        var session = state == "ohne Anmeldung" ? _factory.CreateAnonymousClient() : await _factory.CreateSessionClient("anna");
        var token = state switch
        {
            "ohne Anmeldung" => _factory.CreateAnonymousClient(),
            "anderes Token" => await _factory.CreateTokenClient("anna", "good"),
            _ => await _factory.CreateTokenClient("anna", "probe"),
        };
        await _factory.SetModule("probe", disabled: state == "abgeschaltet", restricted: state == "kein Zugriff");

        foreach (var (client, expected) in new[] { (session, withSession), (token, withToken) })
        {
            var starts = _factory.ModuleStarts;
            var response = await client.GetAsync("/api/probe/ping", Ct);
            Assert.Equal(expected, (int)response.StatusCode);
            Assert.Equal("sandbox; default-src 'none'; frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
            if (expected == 200)
                Assert.Equal("pong", await response.Content.ReadAsStringAsync(Ct));
            else
                Assert.Equal(starts, _factory.ModuleStarts);
        }
    }

    [Fact]
    public async Task Client_cannot_forge_headers()
    {
        var token = await _factory.CreateTokenClient("Jürgen ß", "probe");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/probe/whoami");
        request.Headers.Add("Toolbox-User", Guid.Empty.ToString());
        request.Headers.Add("toolbox-roles", "editor");
        request.Headers.Add("TOOLBOX-SECRET", "falsch");
        request.Headers.Add("Toolbox-Caller", "agent");
        request.Headers.Add("Toolbox-Neu", "x");
        request.Headers.Add("Cookie", "a=b");
        request.Headers.Add("X-Eigenes", "bleibt");

        var me = (await (await token.SendAsync(request, Ct)).Content.ReadFromJsonAsync<WhoAmI>(Ct))!;

        Assert.Equal((await _factory.UserId("Jürgen ß"), "Jürgen ß", false), (me.Id, me.Name, me.Editor));
        Assert.Equal("token", me.Headers["Toolbox-Caller"]);
        Assert.Equal("J%C3%BCrgen%20%C3%9F", me.Headers["Toolbox-User-Name"]);
        Assert.Equal("", me.Headers.GetValueOrDefault("Toolbox-Roles", ""));
        Assert.Equal("bleibt", me.Headers["X-Eigenes"]);
        Assert.Equal(64, me.Headers["Toolbox-Secret"].Length);
        Assert.All((string[])["Toolbox-Neu", "Cookie", "Authorization"], name => Assert.DoesNotContain(name, me.Headers));
    }

    [Fact]
    public async Task Session_is_named_as_caller_and_its_cookie_stays_here()
    {
        var me = (await (await _factory.CreateSessionClient("anna")).GetFromJsonAsync<WhoAmI>("/api/probe/whoami", Ct))!;
        Assert.Equal("session", me.Headers["Toolbox-Caller"]);
        Assert.DoesNotContain("Cookie", me.Headers);
    }

    [Fact]
    public async Task Response_cannot_touch_the_toolbox()
    {
        var client = await _factory.CreateSessionClient("anna");
        var response = await client.GetAsync("/api/probe/html", Ct);

        Assert.Equal("<script>alert(1)</script>", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("\"abc\"", response.Headers.ETag!.Tag);
        Assert.Equal("a.html", response.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("sandbox; default-src 'none'; frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        // Der Kern selbst darf hier seine Sitzung verlängern.
        Assert.DoesNotContain(
            response.Headers.NonValidated.Where(header => header.Key == "Set-Cookie").SelectMany(header => header.Value),
            cookie => cookie.StartsWith("sitzung"));
        Assert.All(
            (string[])
            [
                "Clear-Site-Data", "Service-Worker-Allowed", "Access-Control-Allow-Origin",
                "X-Eigenes", "X-Accel-Redirect", "X-Sendfile", "NEL", "Report-To", "Reporting-Endpoints", "Refresh",
                "Accept-CH", "Content-Security-Policy-Report-Only", "Access-Control-Allow-Credentials", "Strict-Transport-Security", "Alt-Svc", "WWW-Authenticate",
            ],
            name => Assert.False(response.Headers.Contains(name), name));
    }

    [Fact]
    public async Task Foreign_origin_is_rejected_before_the_module()
    {
        var client = await _factory.CreateSessionClient("anna");
        var starts = _factory.ModuleStarts;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/probe/notes") { Content = new StringContent("x") };
        request.Headers.Add("Origin", "https://example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request, Ct)).StatusCode);
        Assert.Equal(starts, _factory.ModuleStarts);
    }

    [Fact]
    public async Task Module_that_cannot_start_answers_503_and_degrades_health()
    {
        var client = await _factory.CreateSessionClient("anna");
        // Ein Stand, den das Paket nicht kennt.
        var data = Path.Combine(_factory.ModulesDirectory, "probe", "data");
        FakeProcess.WriteVersion(data, 9);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
            var response = await client.GetAsync("/api/probe/ping", Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
            Assert.Contains("„Probe“ startet gerade nicht", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal("Degraded", await client.GetStringAsync("/health", Ct));

        await _factory.SetModule("probe", disabled: true);
        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
        await _factory.SetModule("probe");

        File.Delete(Path.Combine(data, "module.db"));
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
    }

    [Fact]
    public async Task Admin_sees_why_a_module_is_broken()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var data = Path.Combine(_factory.ModulesDirectory, "probe", "data");
        FakeProcess.WriteVersion(data, 9);
        for (var i = 0; i < 3; i++)
            await admin.GetAsync("/api/probe/ping", Ct);

        var module = (await admin.GetFromJsonAsync<JsonElement>("/api/modules/admin", Ct))
            .GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("id").GetString() == "probe");
        Assert.False(module.GetProperty("active").GetBoolean());
        Assert.Equal("Die Daten sind auf Stand 9, das Modul erwartet 1.", module.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Switching_off_ends_the_process()
    {
        var admin = await _factory.CreateAdminClient("anna");
        await admin.GetStringAsync("/api/probe/ping", Ct);
        Assert.True(_factory.ModuleIsRunning("probe"));

        (await admin.PutAsJsonAsync("/api/modules/probe/access",
            new { enabled = false, everyone = true, users = Array.Empty<Guid>(), groups = Array.Empty<string>() }, Ct))
            .EnsureSuccessStatusCode();

        for (var i = 0; i < 200 && _factory.ModuleIsRunning("probe"); i++)
            await Task.Delay(10, Ct);
        Assert.False(_factory.ModuleIsRunning("probe"));
    }

    [Fact]
    public async Task Module_without_a_process_has_no_routes()
    {
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"],
            Manifest = json =>
            {
                foreach (var field in (string[])["run", "dataVersion", "cleanupHours", "heavy"])
                    json.Remove(field);
            },
        };
        var client = await factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/probe/ping", Ct)).StatusCode);
        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
    }

    /// <summary>Wie <c>PageOnly</c> es packt: module.json und web/, sonst nichts.</summary>
    [Fact]
    public async Task A_module_with_only_a_page_is_installed_and_shown()
    {
        var image = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        try
        {
            var file = TestPackages.Zip(image, "neu", dataVersion: null, manifest: json => { json.Remove("run"); json.Remove("heavy"); });
            using (var package = ZipFile.OpenRead(file))
                Assert.Equal(["module.json", "web/index.html"], package.Entries.Select(entry => entry.FullName));

            using var factory = new ToolboxFactory { AllowInstalledModules = false, Settings = { ["Modules:Packages"] = image } };
            var client = await factory.CreateSessionClient("anna");

            var module = (await client.GetFromJsonAsync<List<Client.ModuleInfo>>("/api/modules", Ct))!.Single(m => m.Id == "neu");
            Assert.Equal((true, true, null), (module.Active, module.HasPage, module.Error));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/m/neu", Ct)).StatusCode);
            var page = (await client.GetFromJsonAsync<Client.ModulePage>("/api/modules/neu/page", Ct))!;
            Assert.Equal("<p>", await factory.CreateAnonymousClient().GetStringAsync(page.Url, Ct));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/ping", Ct)).StatusCode);
            Assert.Equal(0, factory.ModuleStarts);
            Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
        }
        finally
        {
            Directory.Delete(image, recursive: true);
        }
    }

    [Fact]
    public async Task Real_process_end_to_end()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], RealProcesses = true };
        var client = await factory.CreateSessionClient("anna");

        (await client.PostAsync("/api/probe/notes", new StringContent("merken"), Ct)).EnsureSuccessStatusCode();
        factory.Clock.Advance(TimeSpan.FromMinutes(10));
        for (var i = 0; i < 500 && factory.ModuleIsRunning("probe"); i++)
            await Task.Delay(10, Ct);
        Assert.False(factory.ModuleIsRunning("probe"));
        Assert.Equal("merken", Assert.Single((await client.GetFromJsonAsync<List<Note>>("/api/probe/notes", Ct))!).Text);

        var crash = await client.GetAsync("/api/probe/crash", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, crash.StatusCode);
        Assert.Contains("„Probe“ ist abgestürzt", await crash.Content.ReadAsStringAsync(Ct));
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
    }

    [Theory]
    [InlineData("/api/probe/crash")]
    [InlineData("/api/probe/crash-half")]
    public async Task After_a_crash_the_next_request_starts_the_module_again(string crash)
    {
        // Die Verbindung bricht ab, bevor der Kern vom Ende des Prozesses erfährt. Hier dauert das besonders lange.
        using var factory = new ToolboxFactory
        {
            Packages = ["probe"],
            RealProcesses = true,
            ReplaceServices = services => services.AddSingleton<IModuleLauncher>(
                provider => new LateLauncher(ActivatorUtilities.CreateInstance<ProcessLauncher>(provider))),
        };
        var client = await factory.CreateSessionClient("anna");
        try
        {
            Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync(crash, Ct)).StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // Mitten in der Antwort bleibt nur der Abbruch.
        }
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
    }

    private sealed class LateLauncher(IModuleLauncher inner) : IModuleLauncher
    {
        public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output) => new LateProcess(inner.Start(launch, output));
    }

    private sealed class LateProcess(IModuleProcess inner) : IModuleProcess
    {
        public Task<int> Exited { get; } = LateAsync(inner);

        public void RequestStop() => inner.RequestStop();

        public void Kill() => inner.Kill();

        private static async Task<int> LateAsync(IModuleProcess process)
        {
            var code = await process.Exited;
            await Task.Delay(400);
            return code;
        }
    }
}
