using System.Globalization;
using System.Net.Mime;
using System.Text;
using Microsoft.Extensions.Primitives;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Share;

/// <summary>Die Routen, die es am öffentlichen Port gibt. Gefüllt wird sie nur vor dem Start.</summary>
public sealed class PublicRoutes : EndpointDataSource
{
    private readonly List<Endpoint> _endpoints = [];

    public override IReadOnlyList<Endpoint> Endpoints => _endpoints;

    public void Add(IEnumerable<Endpoint> endpoints) => _endpoints.AddRange(endpoints);

    public override IChangeToken GetChangeToken() => new CancellationChangeToken(CancellationToken.None);
}

/// <summary>
/// Der Bereich ohne Anmeldung, an einem eigenen Port. Er hat eine eigene Kette von Schritten mit eigener
/// Routentabelle: Webseite, API und Anmeldung kommen darin nicht vor. Was dazugehört, entscheidet allein der Port,
/// an dem die Verbindung ankam, nie eine Kopfzeile: die kann jeder schreiben.
/// </summary>
public static class PublicSite
{
    private const int MaxBodyBytes = 4096;

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; "
        + "form-action 'none'; frame-ancestors 'none'";

    public static IServiceCollection AddToolboxShare(this IServiceCollection services, ShareSettings settings)
        => services
            .AddSingleton(settings)
            .AddSingleton<PublicRoutes>()
            .AddSingleton<PublicLimiter>()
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
            return next(context);
        });
        site.UseExceptionHandler();
        site.UseTrustedProxyHeaders(config);
        site.Use(AnswerWithPageAsync);
        site.Use(LimitAsync);
        site.UseRouting();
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
    }

    private static async Task LimitAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.RequestServices.GetRequiredService<PublicLimiter>().TryEnter(context.Connection.RemoteIpAddress))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        // Gleich ganz gelesen gilt die Grenze immer, auch ohne Längenangabe und egal, was eine Route selbst einstellt.
        var body = new byte[MaxBodyBytes + 1];
        int length;
        try
        {
            length = context.Request.ContentLength > MaxBodyBytes
                ? body.Length
                : await context.Request.Body.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, context.RequestAborted);
        }
        catch (BadHttpRequestException ex)
        {
            // Kaputt oder zu langsam geschickt. Als Ausnahme stünde das als Fehler im Log, und das könnte jeder füllen.
            context.Response.StatusCode = ex.StatusCode;
            return;
        }
        if (length > MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        context.Request.Body = new MemoryStream(body, 0, length, writable: false);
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
