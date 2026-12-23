namespace Toolbox.Host.Auth;

/// <summary>
/// Lehnt schreibende Anfragen fremder Herkunft ab, denn der Browser schickt das Cookie auch dann mit.
/// Anfragen mit Bearer-Token sind ausgenommen: den Header kann eine fremde Seite nicht setzen.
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
            return true;

        if (request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return true;

        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
            return site is "same-origin" or "none";

        var origin = request.Headers.Origin.ToString();
        return origin.Length == 0 || MatchesHost(origin, request.Host);
    }

    // Ohne Schema: hinter einem Proxy sieht der Kern unter Umständen http, der Browser https.
    private static bool MatchesHost(string origin, HostString host)
        => Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && string.Equals(uri.Host, host.Host, StringComparison.OrdinalIgnoreCase)
            && (host.Port is { } port ? uri.Port == port : uri.IsDefaultPort);
}
