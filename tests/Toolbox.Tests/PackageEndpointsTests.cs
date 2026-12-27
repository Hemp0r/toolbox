using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Endpoints;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Pakete über die API hochladen, installieren und entfernen.</summary>
public sealed class PackageEndpointsTests : IDisposable
{
    private const string Overview = "/api/modules/admin";
    private const string Uploads = "/api/modules/uploads";
    private static readonly string NoContentHash = new('0', 64);
    private static readonly object Everyone = new { enabled = true, everyone = true, users = Array.Empty<Guid>(), groups = Array.Empty<string>() };

    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory;

    public PackageEndpointsTests() => _factory = new ToolboxFactory
    {
        Settings =
        {
            ["Modules:AllowUpload"] = "true", ["Modules:AllowUnprotected"] = "true", ["Modules:AllowCommunity"] = "true",
            ["Modules:Packages"] = Path.Combine(_zips, "image"),
        },
        ReplaceServices = services => services.AddSingleton(new HttpsDownload(new NoNetwork(), new NoNetwork(), TimeProvider.System)),
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Staging => Path.Combine(_factory.ModulesDirectory, ".neu");

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
    }

    [Fact]
    public async Task Dropped_upload_never_deletes_a_package_in_use()
    {
        await _factory.CreateSessionClient("anna");
        var clock = new FakeTimeProvider();
        using var uploads = new PackageUploads(
            _factory.Services.GetRequiredService<ModuleStorage>(), _factory.Services.GetRequiredService<PackageStore>(), true, clock);
        var zip = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, "neu"), Ct);
        var id = uploads.Create(zip.Length);
        await uploads.AppendAsync(id, 0, new MemoryStream(zip), Ct);
        var package = await uploads.CheckAsync(id, Ct);

        // Der Upload verfällt genau dann, während der Auftrag das Paket übernimmt.
        var expiry = Task.CompletedTask;
        Assert.True(uploads.TryUse(package, _ =>
        {
            expiry = Task.Run(() => clock.Advance(TimeSpan.FromHours(2)), Ct);
            Thread.Sleep(300);
        }));
        await expiry;
        Assert.True(File.Exists(Path.Combine(package.Folder, "module.json")));
    }

    public static TheoryData<string, string> Routes => new()
    {
        { "PUT", "/api/modules/{id}/access" },
        { "POST", "/api/modules/catalog/refresh" },
        { "POST", "/api/modules/catalog/load" },
        { "DELETE", "/api/modules/catalog/load" },
        { "POST", "/api/modules/catalog/sources" },
        { "POST", "/api/modules/catalog/sources/remove" },
        { "POST", "/api/modules/uploads" },
        { "PUT", "/api/modules/uploads/{id:guid}" },
        { "POST", "/api/modules/uploads/{id:guid}/check" },
        { "DELETE", "/api/modules/uploads/{id:guid}" },
        { "POST", "/api/modules/{id}/install" },
        { "POST", "/api/modules/{id}/update" },
        { "POST", "/api/modules/{id}/back" },
        { "POST", "/api/modules/{id}/remove" },
        { "DELETE", "/api/modules/{id}/data" },
        { "GET", "/api/modules/{id}/output" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Every_route_needs_an_admin_session(string method, string route)
    {
        var path = route.Replace("{id:guid}", $"{Guid.NewGuid()}").Replace("{id}", "good") + "?offset=0";
        var admin = await _factory.CreateAdminClient("anna");

        Assert.DoesNotContain(await Try(admin), (HttpStatusCode[])[HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized]);
        Assert.Equal(HttpStatusCode.Forbidden, await Try(await _factory.CreateSessionClient("bert")));
        Assert.Equal(HttpStatusCode.Forbidden, await Try(await _factory.CreateTokenClient("anna", "good")));
        Assert.Equal(HttpStatusCode.NotFound, await Try(await _factory.CreateAgentClient("anna", "good", write: true)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Try(_factory.CreateAnonymousClient()));
        if (method != "GET")
            Assert.Equal(HttpStatusCode.Forbidden, await Try(admin, "https://evil.example"));

        async Task<HttpStatusCode> Try(HttpClient client, string? origin = null)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method != "GET")
                request.Content = JsonContent.Create(new { });
            if (origin is not null)
                request.Headers.Add("Origin", origin);
            return (await client.SendAsync(request, Ct)).StatusCode;
        }
    }

    [Fact]
    public async Task No_route_is_missing_above()
    {
        await _factory.CreateSessionClient("anna");
        var found = _factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => (Route: "/" + endpoint.RoutePattern.RawText!.TrimStart('/'),
                Methods: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(endpoint => endpoint.Route.StartsWith("/api/modules/", StringComparison.Ordinal))
            .Select(endpoint => $"{endpoint.Methods.Single()} {endpoint.Route}")
            .Distinct().Order(StringComparer.Ordinal);

        // Für diese drei gelten eigene Regeln, siehe ModuleAdministrationTests, SetupTests und ModulePageTests.
        var expected = Routes.Select(row => $"{row.Data.Item1} {row.Data.Item2}")
            .Concat(["GET /api/modules/admin", "POST /api/modules/setup", "GET /api/modules/{id}/page"]);
        Assert.Equal(expected.Order(StringComparer.Ordinal), found);
    }

    [Fact]
    public async Task Upload_is_off_by_default()
    {
        using var factory = new ToolboxFactory();
        var admin = await factory.CreateAdminClient("anna");

        var refused = await admin.PostAsJsonAsync(Uploads, new { size = 100 }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("Modules__AllowUpload", await refused.Content.ReadAsStringAsync(Ct));
        Assert.False((await admin.GetFromJsonAsync<JsonElement>(Overview, Ct)).GetProperty("allowUpload").GetBoolean());
        Assert.False(Directory.Exists(factory.ModulesDirectory));
    }

    /// <summary>Am neuen Recht erkennt die Webseite, dass sie vor dem Update fragen muss.</summary>
    [Fact]
    public async Task A_new_public_way_counts_as_a_new_right()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var first = await Upload(admin, "1.0.0", json => PublicPackage.Set(json, "GET /s/{key}"));
        Assert.Equal(["public"], first.NewRights);
        Assert.Equal([new("GET", "/s/{key}", 4096)], first.Public);
        Assert.Equal([new("GET", "/s/{key}", 4096)], first.NewPublic);
        await Accepted(admin, "install", new { first.Content, rules = new { enabled = true, everyone = true, users = Array.Empty<Guid>(), groups = Array.Empty<string>() } });

        var more = await Upload(admin, "1.1.0", json => PublicPackage.Set(json, "GET /s/{id}", "POST /s/{id}"));
        Assert.Equal(["public"], more.NewRights);
        Assert.Equal([new("GET", "/s/{id}", 4096), new("POST", "/s/{id}", 4096)], more.Public);
        Assert.Equal([new("POST", "/s/{id}", 4096)], more.NewPublic);

        var same = await Upload(admin, "1.2.0", json => PublicPackage.Set(json, "GET /s/{id}"));
        Assert.Equal((0, 0), (same.NewRights.Count, same.NewPublic.Count));
    }

    [Fact]
    public async Task Upload_in_parts_then_install_update_and_remove()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var preview = await Upload(admin, "1.0.0", json =>
        {
            json["rights"] = new JsonArray("network");
            json["roles"] = new JsonArray(new JsonObject { ["id"] = "editor", ["name"] = "Bearbeiten", ["description"] = "Darf ändern" });
        }, parts: 3);
        Assert.Equal(("neu", "Probe", "1.0.0", PackageSource.Upload, null, null),
            (preview.Id, preview.Name.ToString(), preview.Version, preview.Source, preview.Installed, preview.Error?.ToString()));
        Assert.Equal("network", Assert.Single(preview.Rights));
        Assert.Equal("network", Assert.Single(preview.NewRights));
        Assert.Equal("Bearbeiten", Assert.Single(preview.Roles).Name.ToString());

        var user = await _factory.UserId("anna");
        await Accepted(admin, "install", new
        {
            preview.Content,
            rules = new
            {
                enabled = true, everyone = false, users = new[] { user }, groups = Array.Empty<string>(),
                roles = new { editor = new { users = new[] { user }, groups = Array.Empty<string>() } },
            },
        });
        Assert.Equal("1.0.0", await admin.GetStringAsync("/api/neu/version", Ct));
        var module = (await View(admin)).Modules.Single(m => m.Id == "neu");
        Assert.Equal((true, false, "1.0.0", PackageSource.Upload, null),
            (module.Active, module.Rules.Everyone, module.Package!.Version, module.Package.Source, module.Package.Previous));
        Assert.Equal([user], module.Rules.Roles!["editor"].Users);
        Assert.Empty(Directory.GetFileSystemEntries(Staging));

        // Das Recht hatte es schon.
        var next = await Upload(admin, "1.1.0", json => json["rights"] = new JsonArray("network"));
        Assert.Equal(("1.0.0", 0), (next.Installed, next.NewRights.Count));
        await Accepted(admin, "update", new { next.Content });
        Assert.Equal("1.1.0", await admin.GetStringAsync("/api/neu/version", Ct));
        Assert.Equal("1.0.0", (await View(admin)).Modules.Single(m => m.Id == "neu").Package!.Previous);

        await Accepted(admin, "back", null);
        Assert.Equal("1.0.0", await admin.GetStringAsync("/api/neu/version", Ct));

        // Erst entfernen, dann die Daten.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/modules/neu/data", Ct)).StatusCode);
        await Accepted(admin, "remove", new { deleteData = false });
        var left = Assert.Single((await View(admin)).Leftovers);
        Assert.Equal(("neu", false), (left.Id, left.Rules.Everyone));
        Assert.InRange(left.Size, 4096, 10_000_000);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/modules/neu/data", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/modules/neu/data", Ct)).StatusCode);
        Assert.Empty((await View(admin)).Leftovers);
        Assert.Equal(["state.json"],
            Directory.GetFileSystemEntries(Path.Combine(_factory.ModulesDirectory, "neu")).Select(Path.GetFileName));
    }

    /// <summary>Die Webseite versteht jede Antwort, und der Server jede ihrer Anfragen.</summary>
    [Fact]
    public async Task Client_of_the_page_speaks_the_same_language()
    {
        var client = new Toolbox.Client.ToolboxClient(await _factory.CreateAdminClient("anna"));
        var user = await _factory.UserId("anna");
        var zip = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, "neu", "1.0.0", manifest: json => json["roles"] =
            new JsonArray(new JsonObject { ["id"] = "editor", ["name"] = "Bearbeiten", ["description"] = "Darf ändern" })), Ct);

        var upload = await client.CreatePackageUploadAsync(zip.Length, Ct);
        Assert.Equal(300, await client.UploadPackagePartAsync(upload.Id, 0, zip.AsMemory(0, 300), Ct));
        // Der Teil war schon da: Es geht dort weiter, wo der Server steht.
        Assert.Equal(300, await client.UploadPackagePartAsync(upload.Id, 0, zip.AsMemory(0, 300), Ct));
        Assert.Equal(zip.Length, await client.UploadPackagePartAsync(upload.Id, 300, zip.AsMemory(300), Ct));
        var package = await client.CheckPackageAsync(upload.Id, Ct);
        await client.InstallModuleAsync(package, new(true, false, [user], [],
            new Dictionary<string, Toolbox.Client.RoleRules> { ["editor"] = new([user], []) }), Ct);
        await Done();

        var overview = await client.GetModuleOverviewAsync(Ct);
        var module = overview.Modules.Single(m => m.Id == "neu");
        Assert.Equal((true, "1.0.0", Toolbox.Client.PackageSource.Upload),
            (overview.AllowUpload, module.Package!.Version, module.Package.Source));
        Assert.Equal([user], module.Rules.Roles!["editor"].Users);
        // So schaltet die Seite ab, ohne die Rollen zu kennen.
        await client.SetModuleRulesAsync("neu", module.Rules with { Enabled = false, Roles = null }, Ct);
        module = (await client.GetModuleOverviewAsync(Ct)).Modules.Single(m => m.Id == "neu");
        Assert.False(module.Rules.Enabled);
        Assert.Equal([user], module.Rules.Roles!["editor"].Users);
        Assert.NotNull(await client.GetModuleOutputAsync("neu", Ct));

        await client.RemoveModuleAsync("neu", deleteData: false, Ct);
        await Done();
        Assert.Equal("neu", Assert.Single((await client.GetModuleOverviewAsync(Ct)).Leftovers).Id);
        await client.DeleteModuleDataAsync("neu", Ct);
        Assert.Empty((await client.GetModuleOverviewAsync(Ct)).Leftovers);

        async Task Done()
        {
            for (var i = 0; i < 1500; i++)
            {
                if ((await client.GetModuleOverviewAsync(Ct)).Job is { Done: true } job)
                {
                    Assert.Null(job.Error);
                    return;
                }
                await Task.Delay(20, Ct);
            }
            Assert.Fail("Der Auftrag wird nicht fertig.");
        }
    }

    [Fact]
    public async Task Upload_continues_after_a_lost_answer()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var zip = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, "neu"), Ct);
        var path = await Create(admin, zip.Length);
        Assert.Equal(HttpStatusCode.NoContent, await Put(admin, path, 0, zip[..300]));

        // Die Antwort ging verloren, der Browser schickt den Teil noch einmal.
        var again = await admin.PutAsync($"{path}?offset=0", new ByteArrayContent(zip[..300]), Ct);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(300, (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("offset").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{path}/check", null, Ct)).StatusCode);

        // Bricht ein Teil ab, zählt nichts davon.
        await Assert.ThrowsAnyAsync<Exception>(() => admin.PutAsync($"{path}?offset=300", new BrokenContent(zip[300..400]), Ct));
        Assert.Equal(HttpStatusCode.NoContent, await Put(admin, path, 300, zip[300..]));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"{path}/check", null, Ct)).StatusCode);
        // Auch die Antwort auf die Prüfung kann verloren gehen.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"{path}/check", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Upload_over_200_MB_is_refused()
    {
        var admin = await _factory.CreateAdminClient("anna");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await admin.PostAsJsonAsync(Uploads, new { size = (200L << 20) + 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Uploads, new { size = 0 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Uploads, new { }, Ct)).StatusCode);

        var path = await Create(admin, 200L << 20);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Put(admin, path, 0, new byte[(20 << 20) + 1]));
        path = await Create(admin, 10);
        Assert.Equal(HttpStatusCode.BadRequest, await Put(admin, path, 0, new byte[11]));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(admin, path, 0, []));
        Assert.Equal(HttpStatusCode.NoContent, await Put(admin, path, 0, new byte[10]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_expires_after_an_hour(bool isChecked)
    {
        var admin = await _factory.CreateAdminClient("anna");
        var zip = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, "neu"), Ct);
        var path = await Create(admin, zip.Length);
        _factory.Clock.Advance(TimeSpan.FromMinutes(59));
        await Put(admin, path, 0, zip);
        if (isChecked)
            (await admin.PostAsync($"{path}/check", null, Ct)).EnsureSuccessStatusCode();
        // Jeder Teil zählt neu.
        _factory.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Single(Directory.GetFileSystemEntries(Staging));

        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(Directory.GetFileSystemEntries(Staging));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{path}/check", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task New_upload_replaces_the_old_one()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var first = await Upload(admin, "1.0.0");
        var path = await Create(admin, 10);
        Assert.Single(Directory.GetFileSystemEntries(Staging));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, "install", new { first.Content, rules = Everyone })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(path, Ct)).StatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(Staging));
    }

    [Fact]
    public async Task Bad_package_says_why()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var path = await Create(admin, 100);
        await Put(admin, path, 0, new byte[100]);
        var refused = await admin.PostAsync($"{path}/check", null, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("ZIP", (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(Staging));

        // In Ordnung, aber hier kein Platz dafür: Das steht schon in der Vorschau.
        Assert.Contains("gehört schon zur Toolbox", (await Upload(admin, "1.0.0", id: "good")).Error?.ToString());
    }

    [Fact]
    public async Task Package_that_does_not_fit_on_the_disk_says_so()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var package = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, "neu", "1.0.0"), Ct);
        var path = await Create(admin, package.Length);
        Assert.Equal(HttpStatusCode.NoContent, await Put(admin, path, 0, package));
        // Statt einer vollen Platte: Hier lässt sich nichts anlegen.
        TestFiles.SetMode(Staging, TestFiles.ReadOnlyFolder);
        try
        {
            using var response = await admin.PostAsync($"{path}/check", null, Ct);
            Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
            Assert.Contains("genug Platz", await response.Content.ReadAsStringAsync(Ct));
        }
        finally
        {
            TestFiles.SetMode(Staging, TestFiles.Open);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{path}/check", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Confirmed_content_must_match()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var seen = await Upload(admin, "1.0.0");
        var other = await Upload(admin, "1.0.0", json => json["rights"] = new JsonArray("network"));

        foreach (var content in (string?[])[seen.Content, NoContentHash, null])
            Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, "install", new { content, rules = Everyone })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, "install", new { other.Content, rules = Everyone }, "anderes")).StatusCode);
        Assert.Null((await View(admin)).Job);

        // Abgelehnte Regeln kosten den Upload nicht.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(admin, "install", new { other.Content })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, "update", new { other.Content })).StatusCode);
        await Accepted(admin, "install", new { other.Content, rules = Everyone });
    }

    [Fact]
    public async Task Second_job_is_409()
    {
        var gate = new TaskCompletionSource();
        _factory.ModuleGates["neu"] = gate.Task;
        var admin = await _factory.CreateAdminClient("anna");
        var package = await Upload(admin, "1.0.0");
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(
            _ => Post(admin, "install", new { package.Content, rules = Everyone })));
        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Accepted);
        foreach (var refused in answers.Where(answer => answer.StatusCode != HttpStatusCode.Accepted))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("schon ein Auftrag", await refused.Content.ReadAsStringAsync(Ct));
        }

        var second = await Post(admin, "remove", new { deleteData = true }, "good");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("Gerade läuft schon ein Auftrag für „neu“",
            (await second.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
        var job = (await admin.GetFromJsonAsync<JsonElement>(Overview, Ct)).GetProperty("job");
        Assert.Equal(("neu", false), (job.GetProperty("moduleId").GetString(), job.GetProperty("done").GetBoolean()));
        Assert.Equal(JsonValueKind.String, job.GetProperty("step").ValueKind);

        gate.SetResult();
        await Finished(admin);
    }

    [Fact]
    public async Task Restart_forgets_uploads()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var package = await Upload(admin, "1.0.0");
        using var again = new ToolboxFactory(dataDirectory: _factory.DataDirectory)
        {
            ModulesDirectory = _factory.ModulesDirectory, Settings = { ["Modules:AllowUpload"] = "true" },
        };
        var client = await again.CreateSessionClient("anna");

        Assert.All(Directory.GetFileSystemEntries(_factory.ModulesDirectory), entry => Assert.Equal(Staging, entry));
        Assert.True(!Directory.Exists(Staging) || Directory.GetFileSystemEntries(Staging).Length == 0);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(client, "install", new { package.Content, rules = Everyone })).StatusCode);
    }

    [Fact]
    public async Task Package_of_the_image_can_be_installed()
    {
        var image = Path.Combine(_zips, "image");
        TestPackages.Zip(image, "neu", manifest: json => json["downloads"] = new JsonArray(
            Download("amd64"), Download("arm64")));
        TestPackages.Zip(image, "good");
        var admin = await _factory.CreateAdminClient("anna");
        for (var i = 0; i < 500 && (await View(admin)).Installable.Count == 0; i++)
            await Task.Delay(20, Ct);

        // "good" gehört schon zum Kern.
        var package = Assert.Single((await View(admin)).Installable);
        Assert.Equal(("neu", PackageSource.Image, null), (package.Id, package.Source, package.Error));
        // Nur für diesen Server, und nur der Host.
        Assert.Equal(new DownloadView("tool", "example.com", 5), Assert.Single(package.Downloads));
        Assert.DoesNotContain("geheim", await admin.GetStringAsync(Overview, Ct));

        Assert.Equal(HttpStatusCode.Accepted, (await Post(admin, "install", new { package.Content, rules = Everyone })).StatusCode);
        // Der Download scheitert. Der Grund steht in der Übersicht.
        Assert.Contains("tool", (await Finished(admin)).Error?.ToString());
        Assert.Single((await View(admin)).Installable);

        static JsonObject Download(string arch) => new()
        {
            ["name"] = "tool", ["arch"] = arch, ["url"] = "https://example.com/tool?schluessel=geheim", ["size"] = 5, ["sha256"] = NoContentHash,
        };
    }

    [Fact]
    public async Task Output_shows_the_last_lines()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var package = await Upload(admin, "1.0.0");
        _factory.ReplaceProcess = (_, output) =>
        {
            output.ReadAsync(new StringReader(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Zeile {i}")))).Wait(Ct);
            return null;
        };
        await Accepted(admin, "install", new { package.Content, rules = Everyone });

        var lines = (await admin.GetFromJsonAsync<string[]>("/api/modules/neu/output", Ct))!;
        Assert.Equal((50, "Zeile 60"), (lines.Length, lines[^1]));
        // Module im Kern haben keine eigene.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/modules/good/output", Ct)).StatusCode);
    }

    private async Task<PackagePreview> Upload(
        HttpClient admin, string version, Action<JsonObject>? manifest = null, int parts = 1, string id = "neu")
    {
        var zip = await File.ReadAllBytesAsync(TestPackages.Zip(_zips, id, version, manifest: manifest), Ct);
        var path = await Create(admin, zip.Length);
        var size = zip.Length / parts + 1;
        for (var offset = 0; offset < zip.Length; offset += size)
            Assert.Equal(HttpStatusCode.NoContent, await Put(admin, path, offset, zip[offset..Math.Min(offset + size, zip.Length)]));
        var response = await admin.PostAsync($"{path}/check", null, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PackagePreview>(Ct))!;
    }

    /// <returns>Der Pfad dieses Uploads.</returns>
    private static async Task<string> Create(HttpClient admin, long size)
    {
        var response = await admin.PostAsJsonAsync(Uploads, new { size }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return $"{Uploads}/{(await response.Content.ReadFromJsonAsync<CreatedUpload>(Ct))!.Id}";
    }

    private static async Task<HttpStatusCode> Put(HttpClient admin, string path, long offset, byte[] part)
        => (await admin.PutAsync($"{path}?offset={offset}", new ByteArrayContent(part), Ct)).StatusCode;

    private static Task<HttpResponseMessage> Post(HttpClient admin, string action, object? body, string id = "neu")
        => admin.PostAsJsonAsync($"/api/modules/{id}/{action}", body, Ct);

    private async Task Accepted(HttpClient admin, string action, object? body)
    {
        var response = await Post(admin, action, body);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        Assert.Null((await Finished(admin)).Error);
    }

    private static async Task<InstallJob> Finished(HttpClient admin)
    {
        for (var i = 0; i < 1500; i++)
        {
            if ((await View(admin)).Job is { Done: true } job)
                return job;
            await Task.Delay(20, Ct);
        }
        throw new TimeoutException("Der Auftrag wird nicht fertig.");
    }

    private static async Task<ModuleOverview> View(HttpClient admin) => (await admin.GetFromJsonAsync<ModuleOverview>(Overview, Ct))!;

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new HttpRequestException("Kein Netz");
    }

    /// <summary>Bricht mittendrin ab.</summary>
    private sealed class BrokenContent(byte[] part) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(part, Ct);
            await stream.FlushAsync(Ct);
            throw new IOException("Verbindung weg");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
