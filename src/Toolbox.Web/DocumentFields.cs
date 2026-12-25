namespace Toolbox.Web;

/// <param name="Text">So steht es auf der Seite.</param>
/// <param name="IsKnown">Ob die Toolbox das Feld kennt oder sein Name wie im Dokument dasteht.</param>
public sealed record DocumentField(string Name, string Text, bool IsKnown);

/// <summary>Deutsche Namen für Metadaten von PDF und DOCX.</summary>
public static class DocumentFields
{
    // In dieser Reihenfolge stehen sie auf der Seite. Vieles steht im PDF doppelt, einmal davon als XMP.
    private static readonly (string Title, string[] Names, bool IsDate)[] Known =
    [
        ("Titel", ["Title", "dc:title"], false),
        ("Autor", ["Author", "dc:creator"], false),
        ("Zuletzt geändert von", ["cp:lastModifiedBy"], false),
        ("Firma", ["Company"], false),
        ("Manager", ["Manager"], false),
        ("Thema", ["Subject", "pdf/dc:description", "docx/dc:subject"], false),
        ("Stichwörter", ["Keywords", "pdf:Keywords", "cp:keywords", "pdf/dc:subject"], false),
        ("Kategorie", ["cp:category"], false),
        ("Kommentar", ["docx/dc:description"], false),
        ("Status", ["cp:contentStatus"], false),
        ("Erstellt", ["CreationDate", "xmp:CreateDate", "dcterms:created"], true),
        ("Geändert", ["ModDate", "xmp:ModifyDate", "dcterms:modified"], true),
        ("Metadaten geändert", ["xmp:MetadataDate"], true),
        ("Zuletzt gedruckt", ["cp:lastPrinted"], true),
        ("Überarbeitung", ["cp:revision"], false),
        ("Bearbeitungszeit in Minuten", ["TotalTime"], false),
        ("Programm", ["Creator", "xmp:CreatorTool", "Application"], false),
        ("Programmversion", ["AppVersion"], false),
        ("PDF erzeugt mit", ["Producer", "pdf:Producer"], false),
        ("Vorlage", ["Template"], false),
        ("Vorschaubild", ["Thumbnail", "Thumb"], false),
        ("Frühere Speicherstände", ["EarlierVersions"], false),
        ("Reste gelöschter Inhalte", ["Leftovers"], false),
        ("Daten einzelner Programme", ["PieceInfo"], false),
        ("Seite oder Element geändert", ["LastModified", "M"], true),
        ("Unlesbare Metadaten (XMP)", ["XMP"], false),
        ("Kennung der Firma (Microsoft 365)", ["clbl:siteId"], false),
        ("Kennung der Vertraulichkeitsstufe", ["clbl:id"], false),
        ("Dateien im DOCX geändert", ["zip:modified"], true),
        ("Kommentar im DOCX", ["zip:comment"], false),
    ];

    private static readonly Dictionary<string, int> Places = Known
        .SelectMany((field, place) => field.Names.Select(name => (name, place))).ToDictionary(f => f.name, f => f.place);

    /// <summary>Erst die bekannten in fester Reihenfolge, dann die übrigen wie im Dokument, Gleiches nur einmal.</summary>
    public static List<DocumentField> From(DocumentInfo info)
        => [.. info.Values.Select(value => (Value: value, Place: Place(info.Type, value.Name)))
            .OrderBy(v => v.Place ?? int.MaxValue)
            .Select(v => v.Place is { } place
                ? new DocumentField(Known[place].Title, Text(v.Value.Value, Known[place].IsDate), true)
                : new DocumentField(v.Value.Name, Text(v.Value.Value, false), false))
            .Distinct()];

    private static int? Place(string type, string name)
        => Places.TryGetValue($"{type}/{name}", out var place) || Places.TryGetValue(name, out place) ? place : null;

    private static string Text(string value, bool isDate) => value.Length == 0 ? "vorhanden" : isDate ? DocumentDate.Text(value) : value;

    /// <summary>"3 Kommentare, 1 Änderung"</summary>
    public static string Remaining(IEnumerable<DocumentRest> rest)
        => string.Join(", ", rest.Select(r => (r.Kind, r.Count == 1) switch
        {
            ("comments", true) => "1 Kommentar",
            ("comments", _) => $"{r.Count} Kommentare",
            ("changes", true) => "1 Änderung",
            ("changes", _) => $"{r.Count} Änderungen",
            ("people", true) => "1 Eintrag im Personenverzeichnis",
            ("people", _) => $"{r.Count} Einträge im Personenverzeichnis",
            ("annotations", true) => "1 Anmerkung",
            ("annotations", _) => $"{r.Count} Anmerkungen",
            ("attachments", true) => "1 Anhang",
            ("attachments", _) => $"{r.Count} Anhänge",
            ("signatures", true) => "1 Unterschrift",
            ("signatures", _) => $"{r.Count} Unterschriften",
            ("variables", true) => "1 Dokumentvariable",
            ("variables", _) => $"{r.Count} Dokumentvariablen",
            ("templates", true) => "1 Pfad zur Vorlage",
            ("templates", _) => $"{r.Count} Pfade zu Vorlagen",
            ("customData", true) => "1 Zusatzdatei (customXml)",
            ("customData", _) => $"{r.Count} Zusatzdateien (customXml)",
            ("paths", true) => "1 Pfad zu einer anderen Datei",
            ("paths", _) => $"{r.Count} Pfade zu anderen Dateien",
            ("mailMerge", true) => "1 Datenquelle für Serienbriefe",
            ("mailMerge", _) => $"{r.Count} Datenquellen für Serienbriefe",
            ("editors", true) => "1 Bearbeitungsrecht",
            ("editors", _) => $"{r.Count} Bearbeitungsrechte",
            ("tasks", true) => "1 Aufgabe",
            ("tasks", _) => $"{r.Count} Aufgaben",
            ("printers", true) => "1 Druckereinstellung",
            ("printers", _) => $"{r.Count} Druckereinstellungen",
            // Gefundene Namen, wo die Toolbox nichts entfernt, und Teile, die sie nicht kennt.
            ("other", true) => "1 weitere Stelle",
            ("other", _) => $"{r.Count} weitere Stellen",
            _ => $"{r.Count} × {r.Kind}",
        }));
}
