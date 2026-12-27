using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Texts;

/// <summary>Welche Sprache jemand bekommt. Dieselbe Regel steht für den Browser in src/Toolbox.Web/wwwroot/start.js.</summary>
public static partial class Languages
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <param name="preferred">Was der Client möchte, das Liebste zuerst.</param>
    /// <returns>Die erste davon, die es gibt, mit ihrer Region. Sonst Englisch.</returns>
    public static CultureInfo Choose(IEnumerable<string> preferred)
    {
        foreach (var tag in preferred)
            if (Known().Match(tag) is { Success: true } match)
            {
                // Nur Sprache und Region: .NET merkt sich jede Kultur für immer, und den Rest wählt der Client frei.
                var language = match.Groups["language"].Value.ToLowerInvariant();
                try
                {
                    return CultureInfo.GetCultureInfo(
                        match.Groups["region"] is { Success: true } region ? $"{language}-{region.Value.ToUpperInvariant()}" : language,
                        predefinedOnly: true);
                }
                catch (CultureNotFoundException)
                {
                    return CultureInfo.GetCultureInfo(language);
                }
            }
        return English;
    }

    /// <summary>
    /// Für Arbeit, die nach der Anfrage weiterläuft. Sie erbt sonst deren Sprache, und das Log soll Englisch sein. Gilt bis zum Ende
    /// der aufrufenden async-Methode.
    /// </summary>
    public static void UseEnglish() => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = English;

    /// <summary>"en" oder "de". Aus dem Namen: Ohne Kulturdaten kennt .NET den Rest nicht.</summary>
    public static string Code(this CultureInfo culture)
        => culture.Name == "de" || culture.Name.StartsWith("de-", StringComparison.Ordinal) ? "de" : "en";

    [GeneratedRegex("^(?<language>en|de)(-[a-z]{4})?(-(?<region>[a-z]{2}))?(-.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Known();
}
