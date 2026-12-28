using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Die Seite eines mitgelieferten Moduls, mit seiner echten API und mit Dateien des Nutzers.</summary>
public abstract class ModulePageTest : BrowserTest
{
    private readonly string _own = Directory.CreateTempSubdirectory("eigene-").FullName;

    /// <summary>Alles unter dieser Adresse sieht <see cref="Intercept"/> zuerst.</summary>
    private readonly string _api;

    protected ModulePageTest(Browsers browsers, string module) : base(browsers) => _api = $"/api/{module}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var others = Toolbox.ReplaceServices;
        Toolbox.ReplaceServices = services =>
        {
            others?.Invoke(services);
            services.AddSingleton<IStartupFilter>(new Interceptor(this));
        };
    }

    /// <summary>
    /// Greift in Anfragen an die API ein, bevor die Toolbox sie sieht: im Kern statt im Browser, denn WebKit verliert beim Abfangen den
    /// Inhalt der Datei. Der zweite Wert lässt die Anfrage durch.
    /// </summary>
    protected Func<HttpContext, Func<Task>, Task>? Intercept { get; set; }

    /// <summary>Eine Datei auf diesem Rechner, wie der Nutzer sie auswählt.</summary>
    protected string OwnFile(string name, long size)
    {
        var path = Path.Combine(_own, name);
        using var file = File.Create(path);
        var random = new Random((int)size);
        var chunk = new byte[1 << 20];
        for (var left = size; left > 0; left -= chunk.Length)
        {
            random.NextBytes(chunk);
            file.Write(chunk, 0, (int)Math.Min(left, chunk.Length));
        }
        return path;
    }

    /// <summary>Die Pausen vor neuen Versuchen dauern sonst zusammen eine halbe Minute.</summary>
    protected static Task HurryAsync(IFrame frame)
        => frame.EvaluateAsync("() => { const wait = window.setTimeout; window.setTimeout = (run, time) => wait(run, time / 50); }");

    protected static Task HeardAsync(IPage page, string text)
        => page.WaitForFunctionAsync("text => document.querySelector('.nur-vorleser[role=status]').textContent === text", text);

    /// <summary>Was den Fokus hat: der Text eines Knopfs, sonst die id.</summary>
    protected static Task<string> FocusAsync(IFrame frame)
        => frame.EvaluateAsync<string>("() => document.activeElement.id || document.activeElement.textContent");

    protected static Task RefuseAsync(HttpContext http, int status, string? detail)
    {
        // Ohne "detail" wie von einem Proxy.
        http.Response.StatusCode = status;
        http.Response.ContentType = detail is null ? "text/html" : "application/problem+json";
        return http.Response.WriteAsync(detail is null ? "<h1>nginx</h1>" : System.Text.Json.JsonSerializer.Serialize(new { status, detail }));
    }

    /// <summary>Die Anfrage kommt an und wirkt, nur die Antwort geht verloren.</summary>
    protected static async Task LoseAnswerAsync(HttpContext http, Func<Task> next)
    {
        http.Features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
        await next();
        http.Abort();
    }

    private sealed class Interceptor(ModulePageTest test) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, pipeline) => test.Intercept is { } intercept && http.Request.Path.StartsWithSegments(test._api)
                ? intercept(http, () => pipeline(http)) : pipeline(http));
            next(app);
        };
    }
}
