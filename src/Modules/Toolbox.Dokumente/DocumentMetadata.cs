namespace Toolbox.Dokumente;

/// <param name="Type">"pdf" oder "docx".</param>
/// <param name="Values">Was „Alle entfernen“ entfernt.</param>
/// <param name="Remaining">Was danach noch im Dokument steckt und Namen oder Zeiten enthalten kann.</param>
internal sealed record DocumentMetadata(string Type, IReadOnlyList<MetadataValue> Values, IReadOnlyList<Remaining> Remaining)
{
    private const int MaxValues = 300, MaxLength = 500;

    public static DocumentMetadata Create(string type, IEnumerable<MetadataValue> values, Counts remaining) => new(
        type,
        [.. values.Select(v => new MetadataValue(Shorten(v.Name), Shorten(v.Value))).Distinct().Take(MaxValues)],
        remaining.ToList());

    private static string Shorten(string text)
    {
        text = text.Trim();
        if (text.Length <= MaxLength)
            return text;
        // Nicht mitten in einem Zeichen, das aus zweien besteht.
        return $"{text[..(char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength)]}…";
    }
}

/// <param name="Name">Wie im Dokument, etwa "Author" oder "dc:creator".</param>
/// <param name="Value">Leer, wenn es nur da ist und kein Text, etwa ein Vorschaubild.</param>
internal sealed record MetadataValue(string Name, string Value);

/// <param name="Kind">Einer der Namen aus <see cref="Counts"/>.</param>
internal sealed record Remaining(string Kind, int Count);

/// <summary>Zählt, was im Dokument bleibt.</summary>
internal sealed class Counts
{
    public const string Comments = "comments", Changes = "changes", People = "people", Annotations = "annotations",
        Attachments = "attachments", Signatures = "signatures", Variables = "variables",
        Templates = "templates", CustomData = "customData",
        Paths = "paths", MailMerge = "mailMerge", Editors = "editors", Tasks = "tasks", Printers = "printers", Other = "other";

    // In dieser Reihenfolge kommen sie auf die Seite.
    private static readonly string[] Kinds =
        [Comments, Changes, People, Annotations, Attachments, Signatures, Variables, Templates, CustomData, Paths, MailMerge, Editors, Tasks,
            Printers, Other];

    private readonly Dictionary<string, int> _counts = [];

    public void Add(string kind) => _counts[kind] = _counts.GetValueOrDefault(kind) + 1;

    public List<Remaining> ToList()
        => [.. Kinds.Where(_counts.ContainsKey).Select(kind => new Remaining(kind, _counts[kind]))];
}
