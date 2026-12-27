using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Abstractions;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Dateien der eigenen API, die der Browser selbst lädt.</summary>
public sealed class SdkDownloadTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string Name = "Größe 😀.txt";

    private protected override ToolboxFactory CreateToolbox() => new()
    {
        Packages = ["probe"],
        Manifest = json => json["name"] = "Probe",
        Mcp = false,
        CreateModule = id => new FileModule(id),
    };

    private sealed class FileModule(string id) : IModule
    {
        public string Id => id;

        public void ConfigureServices(IServiceCollection services, IConfiguration config)
        {
        }

        public void MapEndpoints(RouteGroupBuilder group)
        {
            group.MapGet("/file", () => Results.Text("Inhalt"));
            group.MapGet("/named", () => Results.File("Inhalt"u8.ToArray(), "text/plain", Name));
            group.MapGet("/redirect", (string to) => Results.Redirect(to));
        }

        public void MapTools(ModuleTools tools)
        {
        }
    }

    [Theory, InBoth]
    public async Task A_file_arrives_under_its_name(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        foreach (var call in new[]
        {
            "sdk.download('file?a=ä', arg)", "sdk.download('named')",
            // Nennt die Antwort selbst einen Namen, gilt der.
            "sdk.download('named', 'anders.txt')",
        })
        {
            var download = await page.RunAndWaitForDownloadAsync(async () => Assert.Equal("ok", await ErrorAsync(frame, call, Name)));
            // macOS zerlegt Umlaute in Dateinamen.
            Assert.Equal(Name, download.SuggestedFilename.Normalize());
            Assert.Equal("Inhalt", await File.ReadAllTextAsync(await download.PathAsync(), Ct));
        }

        Assert.Contains("GET /api/probe/file?a=%C3%A4", Requests);
        // Die Seite steht noch.
        Assert.Equal($"{Origin}/m/probe", page.Url);
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('file')"));
    }

    [Theory, InBoth]
    public async Task The_download_stays_in_its_module(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        var before = Requests.Count();

        foreach (var path in new object[]
        {
            "../dateien/x", "/api/tokens", "//example.com", "https://example.com/x", "%2e%2e/dateien/x", "..%2fdateien", "..%252fdateien",
            "..\\dateien", ".\t./dateien", "../probe2/file", "javascript:alert(1)", "blob:https://example.com/x", 5, new string('a', 2001),
        })
            Assert.StartsWith("400 ", await ErrorAsync(frame, "sdk.download(arg)", path));
        foreach (var name in new object[] { "", " ", "a\nb", 5, new string('a', 201) })
            Assert.StartsWith("400 ", await ErrorAsync(frame, "sdk.download('file', arg)", name));

        Assert.Equal(before, Requests.Count());
    }

    /// <summary>Weiterleitungen folgt der Browser hier selbst. Zu einer fremden Adresse verließe er sonst die Toolbox.</summary>
    [Theory, InBoth]
    public async Task A_redirect_never_leaves_the_toolbox(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        var outside = 0;
        await Context.RouteAsync("https://example.com/**", route =>
        {
            Interlocked.Increment(ref outside);
            return route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>Fremd" });
        });

        await frame.EvaluateAsync("sdk.download('redirect?to=https%3A%2F%2Fexample.com%2Fx', 'a.txt')");
        await EventuallyAsync(
            () => Requests.Any(r => r.StartsWith("GET /api/probe/redirect", StringComparison.Ordinal)), "Nichts wurde angefragt.");
        await page.WaitForTimeoutAsync(1000);

        Assert.Equal(0, outside);
        Assert.Equal($"{Origin}/m/probe", page.Url);
        Assert.Single(Context.Pages);
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('file')"));
    }

    [Theory, InBoth]
    public async Task After_the_session_ended_it_leads_to_the_sign_in(string browser)
    {
        var page = await OpenAsync(browser, "/m/probe/berlin?tag=2");
        var frame = await ModuleAsync(page);
        EndSession();

        var login = page.WaitForRequestAsync("**/signin-oidc?**");
        await frame.EvaluateAsync("() => { sdk.download('file', 'a.txt').catch(() => { }); }");
        await login;

        await page.WaitForURLAsync("**/m/probe/berlin?tag=2");
        await ModuleAsync(page);
        // Sonst läge die Meldung, dass niemand angemeldet ist, als Datei beim Nutzer.
        Assert.DoesNotContain("GET /api/probe/file", Requests);
    }

    [Theory, InBoth]
    public async Task For_someone_else_it_is_409(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        await SignInAsync("berta");

        Assert.Equal(
            "409 In diesem Browser ist jetzt jemand anderes angemeldet. Lade die Seite neu.",
            await ErrorAsync(frame, "sdk.download('file', 'a.txt')"));

        Assert.DoesNotContain("GET /api/probe/file", Requests);
    }

    [Theory, InBoth]
    public async Task No_connection_is_status_0(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        await Context.RouteAsync("**/api/me", route => route.AbortAsync());

        Assert.StartsWith("0 ", await ErrorAsync(frame, "sdk.download('file', 'a.txt')"));
    }
}
