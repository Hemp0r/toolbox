using Toolbox.Host.Pages;

namespace Toolbox.Host.Auth;

/// <summary>
/// Lehnt schreibende Anfragen fremder Herkunft ab, denn der Browser schickt das Cookie auch dann mit.
/// Anfragen mit Bearer-Token sind ausgenommen: den Header kann eine fremde Seite nicht setzen.
/// Fremde Seiten dürfen auch nichts einbetten, kein Bild, kein Skript und keinen Rahmen. Fremd ist für den Browser auch die Seite
/// eines Moduls, und sie erreichte so mit dem Cookie andere Module oder verbrauchte die Anmeldeversuche.
/// </summary>
public static class OriginCheck
{
    public static IApplicationBuilder UseOriginCheck(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (IsAllowed(context.Request))
            return next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    });

    private static bool IsAllowed(HttpRequest request)
    {
        var method = request.Method;
        if (!(HttpMethods.IsPost(method) || HttpMethods.IsPut(method)
            || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method)))
            return !IsEmbedded(request);

        if (TokenAuthenticationHandler.IsBearerRequest(request))
            return true;

        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
            return site is "same-origin" or "none";

        var origin = request.Headers.Origin.ToString();
        return origin.Length == 0 || MatchesHost(origin, request.Host);
    }

    // Dateien der Module sind genau dafür da. "empty" sind Skripte, denen fehlt ohne CORS die Antwort, und Agenten im Browser.
    private static bool IsEmbedded(HttpRequest request)
        => request.Headers["Sec-Fetch-Site"].ToString() == "cross-site"
            && request.Headers["Sec-Fetch-Dest"].ToString() is not ("" or "document" or "empty")
            && !request.Path.StartsWithSegments(PageEndpoints.Files);

    // Ohne Schema: hinter einem Proxy sieht der Kern unter Umständen http, der Browser https.
    private static bool MatchesHost(string origin, HostString host)
        => Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && string.Equals(uri.Host, host.Host, StringComparison.OrdinalIgnoreCase)
            && (host.Port is { } port ? uri.Port == port : uri.IsDefaultPort);
}
