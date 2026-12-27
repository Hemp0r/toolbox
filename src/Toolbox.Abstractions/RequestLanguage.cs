using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Toolbox.Abstractions;

/// <summary>Jede Anfrage bekommt ihre Antwort in der Sprache, die der Client am liebsten hat, im Kern und in Modulprozessen gleich.</summary>
public static class RequestLanguage
{
    // Browser schicken eine Handvoll. Eine lange Liste zu sortieren, soll niemand verlangen können.
    private const int MaxLanguages = 50;

    public static void UseRequestLanguage(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var culture = Choose(context.Request);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return next(context);
    });

    public static CultureInfo Choose(HttpRequest request)
        => StringWithQualityHeaderValue.TryParseList(request.Headers.AcceptLanguage, out var languages)
            ? Languages.Choose(languages.Take(MaxLanguages).Where(language => language.Quality is null or > 0)
                .OrderByDescending(language => language.Quality ?? 1).Select(language => language.Value.ToString()))
            : Languages.Choose([]);
}
