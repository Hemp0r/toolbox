using System.Globalization;
using System.Net.Mime;
using System.Text;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Primitives;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Share;

/// <summary>
/// Die Routen, die es am öffentlichen Port gibt. Die der Module im Kern stehen seit dem Start fest, die der installierten kommen
/// und gehen im Betrieb. Jeder Weg gehört nur einem Modul.
/// </summary>
public sealed class PublicRoutes : EndpointDataSource
{
    private readonly Lock _changing = new();
    private readonly Dictionary<string, IReadOnlyList<RouteEndpoint>> _modules = [];

    private volatile IReadOnlyList<Endpoint> _endpoints = [];
    private volatile CancellationTokenSource _changed = new();

    public override IReadOnlyList<Endpoint> Endpoints => _endpoints;

    public override IChangeToken GetChangeToken() => new CancellationChangeToken(_changed.Token);

    /// <returns>Welchen dieser Wege schon ein anderes Modul hat; null, wenn alle frei sind.</returns>
    public Text? FindError(string moduleId, IReadOnlyList<PublicRoute> routes)
        => FindError(moduleId, routes.Select(route => RoutePatternFactory.Parse(route.Path)));

    internal Text? FindError(string moduleId, IEnumerable<RoutePattern> patterns)
    {
        lock (_changing)
        {
            var taken = _modules.Where(module => module.Key != moduleId)
                .SelectMany(module => module.Value.Select(endpoint => (Shape: ShapeOf(endpoint.RoutePattern), Owner: module.Key)))
                .ToLookup(way => way.Shape, way => way.Owner);
            foreach (var shape in patterns.Select(ShapeOf))
                if (taken[shape].FirstOrDefault() is { } other)
                    return T($"The public address \"{shape}\" already belongs to the module \"{other}\".");
            return null;
        }
    }

    /// <summary>Ersetzt alle Wege dieses Moduls.</summary>
    public void Set(string moduleId, IReadOnlyList<RouteEndpoint> endpoints)
    {
        lock (_changing)
        {
            _modules[moduleId] = endpoints;
            Publish();
        }
    }

    public void Remove(string moduleId)
    {
        lock (_changing)
            if (_modules.Remove(moduleId))
                Publish();
    }

    private void Publish()
    {
        _endpoints = [.. _modules.Values.SelectMany(endpoints => endpoints)];
        // Erst das neue Zeichen: Wer das alte hört, holt sich gleich das nächste.
        var before = _changed;
        _changed = new CancellationTokenSource();
        before.Cancel();
    }

    /// <summary>
    /// Der Weg ohne Schreibweise, Namen und Regeln der Parameter. Zwei Module mit demselben Weg kämen sich in die
    /// Quere, auch wenn sich nur die Regeln oder die Methoden unterscheiden.
    /// </summary>
    private static string ShapeOf(RoutePattern pattern)
        => "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content.ToLowerInvariant(),
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart { IsCatchAll: true } => "{*}",
            _ => "{}",
        }))));
}

/// <summary>
/// Der Bereich ohne Anmeldung, an einem eigenen Port. Er hat eine eigene Kette von Schritten mit eigener
/// Routentabelle: Webseite, API und Anmeldung kommen darin nicht vor. Was dazugehört, entscheidet allein der Port,
/// an dem die Verbindung ankam, nie eine Kopfzeile: die kann jeder schreiben.
/// </summary>
public static class PublicSite
{
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; "
        + "form-action 'none'; frame-ancestors 'none'";

    public static IServiceCollection AddToolboxShare(this IServiceCollection services, ShareSettings settings)
        => services
            .AddSingleton(settings)
            .AddSingleton<PublicRoutes>()
            .AddSingleton<PublicLimiter>()
            .AddSingleton<PublicForwarder>()
            .AddScoped<IPublicAccess, PublicAccess>();

    public static void MapShareEndpoints(this IEndpointRouteBuilder app)
        => app.MapGet("/api/share", (ShareSettings settings) => new { settings.Address });

    /// <summary>
    /// Muss vor allem anderen stehen, auch vor dem Routing: Schon das antwortet in manchen Fällen selbst.
    /// </summary>
    public static void UsePublicSite(this WebApplication app, ShareSettings settings, IConfiguration config)
    {
        if (settings.Address is null)
            return;

        var site = BuildSite(app.Services, config);
        app.Use((context, next) => context.Connection.LocalPort == settings.Port ? site(context) : next(context));
    }

    private static RequestDelegate BuildSite(IServiceProvider services, IConfiguration config)
    {
        // Ein eigener und kein Zweig der Anwendung, sonst teilte er sich deren Routentabelle.
        var site = new ApplicationBuilder(services);
        site.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                SetHeaders(context.Response.Headers);
                return Task.CompletedTask;
            });
            // Hier ist niemand angemeldet. So kann auch ein Modul nicht aus Versehen danach fragen.
            context.Request.Headers.Remove("Cookie");
            context.Request.Headers.Remove("Authorization");
            // Was der Kern und seine Webseite einander sagen, kann hier nur gefälscht sein.
            foreach (var name in context.Request.Headers.Keys
                .Where(name => name.StartsWith(ModuleProtocol.HeaderPrefix, StringComparison.OrdinalIgnoreCase)).ToList())
                context.Request.Headers.Remove(name);
            return next(context);
        });
        site.UseExceptionHandler();
        site.UseTrustedProxyHeaders(config);
        site.Use(AnswerWithPageAsync);
        site.Use(LimitAsync);
        site.UseRouting();
        site.Use(HideAsync);
        site.Use(ReadBodyAsync);
        site.UseEndpoints(routes => routes.DataSources.Add(services.GetRequiredService<PublicRoutes>()));
        return site.Build();
    }

    /// <summary>Für die Routen der Module: Auch ein 404 mit eigenem Inhalt soll aussehen wie jeder andere.</summary>
    public static async ValueTask<object?> HideNotFound(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var inner = result;
        while (inner is INestedHttpResult nested)
            inner = nested.Result;
        return inner is IStatusCodeHttpResult { StatusCode: StatusCodes.Status404NotFound }
            ? Results.StatusCode(StatusCodes.Status404NotFound)
            : result;
    }

    private static async Task AnswerWithPageAsync(HttpContext context, RequestDelegate next)
    {
        await next(context);

        var response = context.Response;
        if (response.HasStarted)
            return;
        // Auch 405: Die Antwort verriete sonst, dass es den Weg gibt.
        if (response.StatusCode is StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed)
            await WritePageAsync(response, StatusCodes.Status404NotFound, T($"This link does not exist, or no longer exists."));
        else if (response.StatusCode == StatusCodes.Status413PayloadTooLarge)
            await WritePageAsync(response, response.StatusCode, T($"The request is too large."));
        else if (response.StatusCode == StatusCodes.Status429TooManyRequests)
            await WritePageAsync(response, response.StatusCode, T($"Too many requests. Please wait a minute."));
        else if (response.StatusCode == StatusCodes.Status503ServiceUnavailable)
            await WritePageAsync(response, response.StatusCode, T($"This is not available right now. Try again in a moment."));
    }

    private static Task LimitAsync(HttpContext context, RequestDelegate next)
    {
        if (context.RequestServices.GetRequiredService<PublicLimiter>().TryEnter(context.Connection.RemoteIpAddress))
            return next(context);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return Task.CompletedTask;
    }

    /// <summary>Ab hier ist ein abgeschaltetes Modul oder eine falsche Methode dasselbe wie eine Adresse, die es nie gab.</summary>
    private static async Task HideAsync(HttpContext context, RequestDelegate next)
    {
        // Bei falscher Methode setzt ASP.NET Core einen eigenen Endpunkt ein, der 405 antwortet. Er ist keine Route.
        if (context.GetEndpoint() is not RouteEndpoint endpoint
            || endpoint.Metadata.GetMetadata<PublicModuleRoute>() is { } route
                && !await context.RequestServices.GetRequiredService<PublicForwarder>().ExistsAsync(context, route))
            context.SetEndpoint(null);
        await next(context);
    }

    private static async Task ReadBodyAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint() is not { } endpoint)
        {
            // Nichts gelesen: Hier wartet niemand auf einen Body, und seine Grenze verriete, ob es den Weg gibt.
            await next(context);
            return;
        }

        // Gleich ganz gelesen gilt die Grenze immer, auch ohne Längenangabe und egal, was eine Route selbst einstellt.
        var max = endpoint.Metadata.GetMetadata<PublicModuleRoute>()?.Way.MaxBytes ?? PublicRoute.DefaultMaxBytes;
        var tooLarge = context.Request.ContentLength > max;
        // Wächst mit dem, was wirklich kommt: Sonst belegte jede leere Anfrage gleich so viel, wie die Route erlaubt.
        var body = new MemoryStream();
        try
        {
            var chunk = new byte[4096];
            int read;
            while (!tooLarge && (read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                body.Write(chunk, 0, read);
                tooLarge = body.Length > max;
            }
        }
        catch (BadHttpRequestException ex)
        {
            // Kaputt oder zu langsam geschickt. Als Ausnahme stünde das als Fehler im Log, und das könnte jeder füllen.
            context.Response.StatusCode = ex.StatusCode;
            return;
        }
        if (tooLarge)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        body.Position = 0;
        context.Request.Body = body;
        await next(context);
    }

    // Ohne Verweis auf die Toolbox: Wer hier landet, soll nicht erfahren, was dahinter steht.
    private static Task WritePageAsync(HttpResponse response, int status, Text text)
    {
        var page = Encoding.UTF8.GetBytes(
            $"""
            <!DOCTYPE html>
            <html lang="{CultureInfo.CurrentUICulture.Code()}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width">
            <meta name="color-scheme" content="light dark">
            <title>{text}</title>
            </head>
            <body><p>{text}</p></body>
            </html>

            """);
        response.Clear();
        response.StatusCode = status;
        response.ContentType = $"{MediaTypeNames.Text.Html}; charset=utf-8";
        response.ContentLength = page.Length;
        return response.Body.WriteAsync(page).AsTask();
    }

    private static void SetHeaders(IHeaderDictionary headers)
    {
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Robots-Tag"] = "noindex";
    }
}
