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
            && int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= names.Count
            ? $"{names[number - 1]} {detail[match.Length..]}"
            : detail
        : Status switch
        {
            -1 => null,
            -2 => "Das Ergebnis kam nicht vollständig an. „Start“ versucht es noch einmal.",
            -3 => "Eine der Dateien lässt sich nicht mehr lesen. Entferne sie und wähl sie neu aus.",
            // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
            0 or 502 or 503 or 504 or (>= 520 and <= 530)
                => "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.",
            401 => "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Start“.",
            403 => "Dafür fehlt die Berechtigung.",
            404 => "Das Modul „dokumente“ ist nicht aktiv.",
            413 => "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).",
            _ => $"Unerwartete Antwort (Status {Status}).",
        };

    [GeneratedRegex(@"^(?:Das|Die) ([0-9]+)\. (?:PDF|Datei) ")]
    private static partial Regex Numbered();
}
