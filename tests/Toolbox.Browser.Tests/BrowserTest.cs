using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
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
    private HttpProtocols _protocols = HttpProtocols.Http1AndHttp2;
    private IBrowserContext? _context;
    private Timer? _limit;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ToolboxFactory? _toolbox;

    private protected ToolboxFactory Toolbox => _toolbox ??= CreateToolbox();

    /// <summary>Welche Module laufen, ohne Angabe zwei Testmodule.</summary>
    private protected virtual ToolboxFactory CreateToolbox() => new()
    {
        Packages = ["probe", "probe2"],
        Manifest = json => json["name"] = json["id"]!.GetValue<string>() == "probe" ? "Probe" : "Andere",
        Mcp = false,
    };

    /// <summary>Methode, Pfad und Abfrage jeder Anfrage am Kern, der Pfad schon aufgelöst.</summary>
    protected IEnumerable<string> Requests => _requests;

    protected IBrowserContext Context => _context!;

    protected string Origin { get; private set; } = "";

    /// <summary>Die Sprache des Browsers. Vor <see cref="OpenAsync"/> setzen.</summary>
    protected string Language { get; set; } = "de-DE";

    public virtual ValueTask InitializeAsync()
    {
        Toolbox.ReplaceServices = services => services.AddSingleton<IStartupFilter>(new Recorder(_requests, Toolbox.Authelia));
        Toolbox.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = _protocols;
            listen.UseHttps(Certificate);
        }));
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

    /// <summary>
    /// WebKit für Linux hat mit HTTP/2 eigene Fehler, auch bei einem einfachen "fetch": Reißt eine Antwort ab, wartet es ewig. Bricht
    /// die Seite vor der Antwort ab, erfährt der Server es nicht. Und manchmal lehnt Kestrel die Verbindung ab (ENHANCE_YOUR_CALM).
    /// WebKit auf dem Mac macht das richtig. Unter Linux nimmt es darum HTTP/1.1, außer ein Test braucht mehr als die 6 Verbindungen,
    /// die ein Browser dabei öffnet. Vor <see cref="OpenAsync"/> setzen.
    /// </summary>
    protected bool NeedsHttp2 { get; set; }

    /// <summary>Meldet den Nutzer an und öffnet eine Seite der Toolbox.</summary>
    /// <param name="prepare">
    /// Läuft nach der Anmeldung. Nicht stattdessen eine Seite öffnen und gleich wieder verlassen: Auf so viele abgebrochene Anfragen
    /// antwortet Kestrel auch Chromium mit ENHANCE_YOUR_CALM, und die nächste Seite lädt nicht.
    /// </param>
    protected async Task<IPage> OpenAsync(
        string browser, string path = "/m/probe", int width = 1280, int height = 800, Func<Task>? prepare = null)
    {
        var instance = browsers.Get(browser);
        if (IsWebKitOnLinux(browser) && !NeedsHttp2)
            _protocols = HttpProtocols.Http1;
        Toolbox.StartServer();
        var address = Toolbox.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Origin = $"https://localhost:{new Uri(address).Port}";
        _context = await instance.NewContextAsync(new()
        {
            BaseURL = Origin,
            IgnoreHTTPSErrors = true,
            Locale = Language,
            ViewportSize = new() { Width = width, Height = height },
        });
        _context.SetDefaultTimeout(15_000);
        // Skripte, die nie antworten, kennt Playwright sonst keine Frist. So scheitert der Test, statt zu hängen.
        _limit = new Timer(_ => _ = _context.CloseAsync(), null, TimeSpan.FromSeconds(60), Timeout.InfiniteTimeSpan);
        await SignInAsync("anna");
        if (prepare is not null)
            await prepare();
        var page = await _context.NewPageAsync();
        await page.GotoAsync(path);
        return page;
    }

    /// <summary>
    /// Um den Namen einer heruntergeladenen Datei gelegt, den erwarteten und den gemeldeten: WebKit für Linux macht je nach Rechner aus
    /// jedem Leerzeichen einen Unterstrich, auch auf einer Seite ohne Toolbox. Das auf dem Mac, und damit Safari, lässt sie stehen.
    /// </summary>
    protected static string SavedAs(string browser, string name) => IsWebKitOnLinux(browser) ? name.Replace(' ', '_') : name;

    protected static bool IsWebKitOnLinux(string browser) => browser == Browsers.WebKit && OperatingSystem.IsLinux();

    /// <summary>
    /// Der Dateidialog, den die Handlung öffnet. Playwright fängt ihn erst ab, wenn jemand darauf wartet, und sagt das dem Browser, ohne auf
    /// ihn zu warten. Ist der gerade langsam, öffnet sich der Dialog davor, und niemand erfährt davon. Deshalb zuerst anmelden und die Seite
    /// etwas fragen: Ihre Antwort kommt erst nach der Anmeldung.
    /// </summary>
    protected static async Task<IFileChooser> ChooserAsync(IFrame frame, Func<Task> open)
    {
        frame.Page.FileChooser += Ignore;
        try
        {
            await frame.EvaluateAsync("() => 0");
            return await frame.Page.RunAndWaitForFileChooserAsync(open);
        }
        finally
        {
            frame.Page.FileChooser -= Ignore;
        }

        static void Ignore(object? sender, IFileChooser chooser)
        {
        }
    }

    /// <summary>Dieselbe Person wie bei einer Anmeldung über Authelia mit "sub-" vor dem Namen.</summary>
    protected async Task SignInAsync(string name)
    {
        var response = await Context.APIRequest.GetAsync($"/test/login?name={name}&sub=sub-{name}");
        Assert.Equal(200, response.Status);
    }

    /// <summary>
    /// Die Sitzung läuft auf dem Server ab, wie nach mehr als 8 Stunden ohne Nutzung. Das Cookie bleibt dabei im Browser liegen.
    /// </summary>
    protected void EndSession() => Toolbox.Clock.Advance(TimeSpan.FromHours(9));

    /// <summary>
    /// Die Seite des Moduls, sobald sie fertig geladen ist. Sonst liefe ihre erste Anfrage noch, während der Test Anfragen zählt, den
    /// Nutzer wechselt oder die Uhr stellt.
    /// </summary>
    protected static async Task<IFrame> ModuleAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync(".modul:not([hidden]) > iframe[title]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForFunctionAsync("() => window.sdk && window.loaded?.then(() => true)");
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
