using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Web;

/// <summary>Was Pdf.razor.js über eine Anfrage der Seite "PDF" weiß; das Ergebnis selbst bleibt dort.</summary>
/// <param name="Status">
/// Der HTTP-Status. 0: keine Antwort, -1: abgebrochen, -2: die Antwort endete mittendrin, -3: Datei nicht lesbar.
/// </param>
public sealed partial record PdfResult(int Status, long Size, string? Detail)
{
    /// <param name="names">Die gesendeten Dateien. Die Toolbox kennt nur ihre Nummer: "Das 2. PDF ist geschützt."</param>
    /// <returns>Was der Nutzer lesen soll; null, wenn er selbst abgebrochen hat.</returns>
    public string? Explain(IReadOnlyList<string> names) => Detail is { } detail
        ? Numbered().Match(detail) is { Success: true } match
            && int.TryParse(match.Groups["number"].Value, CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= names.Count
            ? $"{names[number - 1]} {detail[match.Length..]}"
            : detail
        : Status switch
        {
            -1 => null,
            -2 => T($"The result did not arrive completely. “Start” tries again."),
            -3 => T($"One of the files can no longer be read. Remove it and choose it again."),
            // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
            0 or 502 or 503 or 504 or (>= 520 and <= 530)
                => T($"Toolbox cannot be reached right now. “Start” tries again."),
            401 => T($"Your sign-in has expired. Sign in in a new tab, then click “Start” here again."),
            403 => T($"You do not have permission for this."),
            404 => T($"The module “dokumente” is not active."),
            413 => T($"The reverse proxy does not let files this large through (client_max_body_size)."),
            _ => T($"Unexpected answer (status {Status})."),
        };

    [GeneratedRegex(@"^(?:(?:PDF|File) (?<number>[0-9]+)|(?:Das|Die) (?<number>[0-9]+)\. (?:PDF|Datei)) ")]
    private static partial Regex Numbered();
}
