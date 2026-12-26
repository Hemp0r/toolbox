using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Der ganze Kern an einem echten Port, die Webseite in einem echten Browser.</summary>
public abstract class BrowserTest(Browsers browsers) : IAsyncLifetime
{
    // WebKit nimmt Cookies mit "Secure" ohne HTTPS auch von localhost nicht an.
    private static readonly X509Certificate2 Certificate = CreateCertificate();

    private readonly ConcurrentQueue<string> _requests = new();
    private IBrowserContext? _context;
    private Timer? _limit;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected ToolboxFactory Toolbox { get; } = new()
    {
        Packages = ["probe", "probe2"],
        Manifest = json => json["name"] = json["id"]!.GetValue<string>() == "probe" ? "Probe" : "Andere",
        Mcp = false,
    };

    /// <summary>Methode, Pfad und Abfrage jeder Anfrage am Kern, der Pfad schon aufgelöst.</summary>
    protected IEnumerable<string> Requests => _requests;

    protected IBrowserContext Context => _context!;

    protected string Origin { get; private set; } = "";

    public ValueTask InitializeAsync()
    {
        Toolbox.ReplaceServices = services => services.AddSingleton<IStartupFilter>(new Recorder(_requests, Toolbox.Authelia));
        Toolbox.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(Certificate)));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_limit is not null)
            await _limit.DisposeAsync();
        if (_context is not null)
            await _context.DisposeAsync();
        await Toolbox.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Meldet den Nutzer an und öffnet eine Seite der Toolbox.</summary>
    protected async Task<IPage> OpenAsync(string browser, string path = "/m/probe", int width = 1280, int height = 800)
    {
        var instance = browsers.Get(browser);
        Toolbox.StartServer();
        var address = Toolbox.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Origin = $"https://localhost:{new Uri(address).Port}";
        _context = await instance.NewContextAsync(new()
        {
            BaseURL = Origin,
            IgnoreHTTPSErrors = true,
            ViewportSize = new() { Width = width, Height = height },
        });
        _context.SetDefaultTimeout(15_000);
        // Skripte, die nie antworten, kennt Playwright sonst keine Frist. So scheitert der Test, statt zu hängen.
        _limit = new Timer(_ => _ = _context.CloseAsync(), null, TimeSpan.FromSeconds(60), Timeout.InfiniteTimeSpan);
        await SignInAsync("anna");
        var page = await _context.NewPageAsync();
        await page.GotoAsync(path);
        return page;
    }

    /// <summary>Dieselbe Person wie bei einer Anmeldung über Authelia mit "sub-" vor dem Namen.</summary>
    protected async Task SignInAsync(string name)
    {
        var response = await Context.APIRequest.GetAsync($"/test/login?name={name}&sub=sub-{name}");
        Assert.Equal(200, response.Status);
    }

    /// <summary>
    /// Die Sitzung läuft auf dem Server ab. Nur das Cookie zu löschen genügt nicht: Eine Antwort, die noch unterwegs ist, setzt es
    /// wieder.
    /// </summary>
    protected void EndSession() => Toolbox.Clock.Advance(TimeSpan.FromHours(9));

    /// <summary>Die Seite des Moduls, sobald das SDK darin verbunden ist.</summary>
    protected static async Task<IFrame> ModuleAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync("iframe[title]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForFunctionAsync("() => window.sdk?.user.then(() => true)");
        return frame;
    }

    /// <summary>Wechselt über die Leiste zu einem anderen Modul.</summary>
    protected static async Task<IFrame> SwitchAsync(IPage page, string name)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = name }).ClickAsync();
        await page.WaitForSelectorAsync($"iframe[title={name}]");
        return await ModuleAsync(page);
    }

    /// <summary>Was ein Aufruf des SDK als Fehler meldet, "Status Text"; "ok", wenn er klappt.</summary>
    protected static Task<string> ErrorAsync(IFrame frame, string call, object? argument = null)
        => frame.EvaluateAsync<string>(
            $"async arg => {{ try {{ await ({call}); return 'ok'; }} catch (e) {{ return e.name === 'ToolboxError' ? `${{e.status}} ${{e.detail}}` : `${{e.name}} ${{e.message}}`; }} }}",
            argument);

    /// <summary>Wartet auf etwas, das im Kern geschieht.</summary>
    protected static async Task EventuallyAsync(Func<bool> condition, string message)
    {
        for (var i = 0; i < 300; i++)
        {
            if (condition())
                return;
            await Task.Delay(50, Ct);
        }
        Assert.Fail(message);
    }

    /// <summary>Eine Datei, auf die das Testmodul wartet.</summary>
    protected string GoFile => Path.Combine(Toolbox.TempDirectory, "go");

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    private sealed class Recorder(ConcurrentQueue<string> requests, FakeAuthelia authelia) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, pipeline) =>
            {
                requests.Enqueue($"{context.Request.Method} {context.Request.Path.Value}{context.Request.QueryString}");
                context.Response.OnStarting(() =>
                {
                    if (context.Response.Headers.Location.ToString() is var target
                        && target.StartsWith(FakeAuthelia.Issuer + "/authorize?", StringComparison.Ordinal))
                        context.Response.Headers.Location = ReturnFrom(target);
                    return Task.CompletedTask;
                });
                return pipeline(context);
            });
            next(app);
        };

        // Authelia fragt hier nie nach, sondern schickt sofort zurück.
        private string ReturnFrom(string authorize)
        {
            var query = QueryHelpers.ParseQuery(new Uri(authorize).Query);
            authelia.Nonce = query["nonce"];
            return QueryHelpers.AddQueryString(query["redirect_uri"].ToString(), new Dictionary<string, string?>
            {
                ["code"] = "the-authorization-code",
                ["state"] = query["state"],
            });
        }
    }
}
