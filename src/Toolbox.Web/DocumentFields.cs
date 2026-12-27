namespace Toolbox.Web;

/// <param name="Text">So steht es auf der Seite.</param>
/// <param name="IsKnown">Ob die Toolbox das Feld kennt oder sein Name wie im Dokument dasteht.</param>
public sealed record DocumentField(string Name, string Text, bool IsKnown);

/// <summary>Lesbare Namen für Metadaten von PDF und DOCX.</summary>
public static class DocumentFields
{
    // In dieser Reihenfolge stehen sie auf der Seite. Vieles steht im PDF doppelt, einmal davon als XMP.
    private static readonly (Text Title, string[] Names, bool IsDate)[] Known =
    [
        (Later.T($"Title"), ["Title", "dc:title"], false),
        (Later.T($"Author"), ["Author", "dc:creator"], false),
        (Later.T($"Last modified by"), ["cp:lastModifiedBy"], false),
        (Later.T($"Company"), ["Company"], false),
        (Later.T($"Manager"), ["Manager"], false),
        (Later.T($"Subject"), ["Subject", "pdf/dc:description", "docx/dc:subject"], false),
        (Later.T($"Keywords"), ["Keywords", "pdf:Keywords", "cp:keywords", "pdf/dc:subject"], false),
        (Later.T($"Category"), ["cp:category"], false),
        (Later.T($"Comment"), ["docx/dc:description"], false),
        (Later.T($"Status"), ["cp:contentStatus"], false),
        (Later.T($"Created"), ["CreationDate", "xmp:CreateDate", "dcterms:created"], true),
        (Later.T($"Modified"), ["ModDate", "xmp:ModifyDate", "dcterms:modified"], true),
        (Later.T($"Metadata modified"), ["xmp:MetadataDate"], true),
        (Later.T($"Last printed"), ["cp:lastPrinted"], true),
        (Later.T($"Revision"), ["cp:revision"], false),
        (Later.T($"Editing time in minutes"), ["TotalTime"], false),
        (Later.T($"Program"), ["Creator", "xmp:CreatorTool", "Application"], false),
        (Later.T($"Program version"), ["AppVersion"], false),
        (Later.T($"PDF created with"), ["Producer", "pdf:Producer"], false),
        (Later.T($"Template"), ["Template"], false),
        (Later.T($"Preview picture"), ["Thumbnail", "Thumb"], false),
        (Later.T($"Earlier saved versions"), ["EarlierVersions"], false),
        (Later.T($"Leftovers of deleted content"), ["Leftovers"], false),
        (Later.T($"Data of single programs"), ["PieceInfo"], false),
        (Later.T($"Page or element modified"), ["LastModified", "M"], true),
        (Later.T($"Unreadable metadata (XMP)"), ["XMP"], false),
        (Later.T($"Company ID (Microsoft 365)"), ["clbl:siteId"], false),
        (Later.T($"Sensitivity label ID"), ["clbl:id"], false),
        (Later.T($"Files in the DOCX modified"), ["zip:modified"], true),
        (Later.T($"Comment in the DOCX"), ["zip:comment"], false),
    ];

    private static readonly Dictionary<string, int> Places = Known
        .SelectMany((field, place) => field.Names.Select(name => (name, place))).ToDictionary(f => f.name, f => f.place);

    /// <summary>Erst die bekannten in fester Reihenfolge, dann die übrigen wie im Dokument, Gleiches nur einmal.</summary>
    public static List<DocumentField> From(DocumentInfo info)
        => [.. info.Values.Select(value => (Value: value, Place: Place(info.Type, value.Name)))
            .OrderBy(v => v.Place ?? int.MaxValue)
            .Select(v => v.Place is { } place
                ? new DocumentField(Known[place].Title.ToString(), Shown(v.Value.Value, Known[place].IsDate), true)
                : new DocumentField(v.Value.Name, Shown(v.Value.Value, false), false))
            .Distinct()];

    private static int? Place(string type, string name)
        => Places.TryGetValue($"{type}/{name}", out var place) || Places.TryGetValue(name, out place) ? place : null;

    private static string Shown(string value, bool isDate) => value.Length == 0 ? T($"present") : isDate ? DocumentDate.Text(value) : value;

    /// <summary>"3 Kommentare, 1 Änderung"</summary>
    public static string Remaining(IEnumerable<DocumentRest> rest)
        => string.Join(", ", rest.Select(r => (r.Kind, r.Count == 1) switch
        {
            ("comments", true) => T($"1 comment"),
            ("comments", _) => T($"{r.Count} comments"),
            ("changes", true) => T($"1 change"),
            ("changes", _) => T($"{r.Count} changes"),
            ("people", true) => T($"1 entry in the list of people"),
            ("people", _) => T($"{r.Count} entries in the list of people"),
            ("annotations", true) => T($"1 annotation"),
            ("annotations", _) => T($"{r.Count} annotations"),
            ("attachments", true) => T($"1 attachment"),
            ("attachments", _) => T($"{r.Count} attachments"),
            ("signatures", true) => T($"1 signature"),
            ("signatures", _) => T($"{r.Count} signatures"),
            ("variables", true) => T($"1 document variable"),
            ("variables", _) => T($"{r.Count} document variables"),
            ("templates", true) => T($"1 path to the template"),
            ("templates", _) => T($"{r.Count} paths to templates"),
            ("customData", true) => T($"1 additional file (customXml)"),
            ("customData", _) => T($"{r.Count} additional files (customXml)"),
            ("paths", true) => T($"1 path to another file"),
            ("paths", _) => T($"{r.Count} paths to other files"),
            ("mailMerge", true) => T($"1 data source for mail merge"),
            ("mailMerge", _) => T($"{r.Count} data sources for mail merge"),
            ("editors", true) => T($"1 editing permission"),
            ("editors", _) => T($"{r.Count} editing permissions"),
            ("tasks", true) => T($"1 task"),
            ("tasks", _) => T($"{r.Count} tasks"),
            ("printers", true) => T($"1 printer setting"),
            ("printers", _) => T($"{r.Count} printer settings"),
            // Gefundene Namen, wo die Toolbox nichts entfernt, und Teile, die sie nicht kennt.
            ("other", true) => T($"1 other place"),
            ("other", _) => T($"{r.Count} other places"),
            _ => $"{r.Count} × {r.Kind}",
        }));
}
