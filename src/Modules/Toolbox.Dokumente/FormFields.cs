using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Toolbox.Dokumente;

/// <summary>
/// Macht ausgefüllte Formularfelder zu festem Text der Seite. Felder verschiedener Seiten hängen oft an einem
/// gemeinsamen Oberfeld, und darüber nähme qpdf mit einer Seite auch die Eingaben aller anderen mit.
/// </summary>
internal static partial class FormFields
{
    // Hierhin kommen Links und Notizen, solange qpdf arbeitet: Auch sie machte es sonst zu einem festen Bild.
    private const string Kept = "/ToolboxKept";

    private const int Hidden = 1 << 1, Print = 1 << 2, NoView = 1 << 5;
    private const int Password = 1 << 13, PushButton = 1 << 16;

    // Was WinAnsi zwischen 0x80 und 0x9F hat; der Rest ist Latin-1.
    private const string WinAnsi = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";

    /// <param name="pages">Diese Seiten will der Nutzer; null für alle. Nur dort müssen die Eingaben sichtbar bleiben.</param>
    /// <returns>false, wenn dabei Eingaben verloren gingen. Dann ist die Datei nicht mehr zu gebrauchen.</returns>
    public static bool Flatten(string file, PageRange? pages)
    {
        var form = Read(file);
        if (form.IsBuiltByViewer)
            return false;
        if (form.Pages.All(p => p.Widgets.Count == 0))
            return true;

        var drawn = form.NeedsDrawing;
        if (drawn)
        {
            // Zeichnet Text und Auswahl neu, aber nicht alles richtig. Was stimmt, zeigt erst das Ergebnis.
            Qpdf.Rewrite(file, "--generate-appearances");
            form = Read(file);
        }
        foreach (var page in form.Pages.Where(p => pages?.Contains(p.Number) ?? true))
        {
            if (!page.Widgets.All(widget => IsShown(form, widget, drawn)))
                return false;
        }

        // Felder ohne Bild ließe qpdf stehen, samt Oberfeld. Deshalb kommen nur die mit Bild überhaupt mit.
        Update(file, form.Pages.Select(p => (p.Id, Change(p.Value, page =>
        {
            page["/Annots"] = List(p.Widgets.Where(w => w.IsVisible && w.Picture is not null).Select(w => w.Source));
            page[Kept] = List(p.Others);
            page.Remove("/AA");
        }))), "--flatten-annotations=all", "--remove-acroform");

        var objects = new PdfObjects(file);
        var ids = objects.PageIds();
        objects.Load(ids);
        Update(file, ids.Select(id => (Id: id, Value: objects.Get(id)))
            .Where(p => p.Value.TryGetProperty("/Annots", out _) || p.Value.TryGetProperty(Kept, out _))
            .Select(p => (p.Id, Change(p.Value, page =>
            {
                page.Remove("/Annots");
                if (page[Kept] is JsonArray { Count: > 0 } kept)
                    page["/Annots"] = kept.DeepClone();
                page.Remove(Kept);
            }))));
        return true;
    }

    /// <summary>Ob die Eingabe auf der Seite steht, wenn aus dem Feld sein Bild wird.</summary>
    private static bool IsShown(Form form, Widget widget, bool drawn)
    {
        // Vorher nicht zu sehen, also fehlt auch nachher nichts.
        if (!widget.IsVisible)
            return true;
        // Ohne Verzeichnis, so speichert PDFKit von Apple, nennt qpdf keine Felder.
        if (form.Directory.ValueKind != JsonValueKind.Object)
            return widget.Picture is not null || !(IsFilled(widget.Value) || IsFilled(form.Objects.Follow(widget.Value, "/Parent")));
        // Steht das Feld ohne Verweis auf der Seite, kennt qpdf seinen Inhalt nicht.
        if (!form.Fields.TryGetValue(widget.Id, out var field))
            return widget.Picture is not null && !drawn;
        var value = field.Get("value");
        var flags = field.Int("fieldflags");
        switch (field.Text("fieldtype"))
        {
            case "/Btn" when (flags & PushButton) == 0 && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } state && state != "/Off":
                // Bei mehreren zur Auswahl gehört der gewählte Zustand nur zu einem davon.
                return widget.States.Contains(state) ? widget.State == state && widget.Picture is not null : widget.States.Count > 0;
            case "/Tx" or "/Ch" when !IsEmpty(value):
                return widget.Picture is not null && (!drawn || IsDrawnRight(form, widget, field, value, flags));
            default:
                return true;
        }
    }

    private static bool IsFilled(JsonElement field) => field.Get("/V") is var value && !IsEmpty(value) && field.Text("/V") != "/Off";

    private static bool IsEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is "u:" or "b:" or "",
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        _ => false,
    };

    /// <summary>
    /// qpdf ersetzt unbekannte Zeichen durch "?", schreibt alles in eine Zeile, schneidet Langes ab und zeigt bei einer
    /// Auswahl den internen Wert. Im Zweifel gilt es als falsch.
    /// </summary>
    private static bool IsDrawnRight(Form form, Widget widget, JsonElement field, JsonElement value, int flags)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not ['u', ':', .. var text]
            || text.Any(char.IsControl) || field.Text("fieldtype") == "/Tx" && (flags & Password) != 0)
            return false;
        if (field.Text("fieldtype") == "/Ch"
            && !field.Get("choices").Items().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == text))
            return false;

        var (dictionary, data) = form.Objects.Stream(widget.Picture!);
        var content = Encoding.Latin1.GetString(data);
        if (FontAndSize().Matches(content) is not [.., var font]
            || !double.TryParse(font.Groups[2].Value, CultureInfo.InvariantCulture, out var size)
            || !Drawn().Matches(content).Any(m => Decode(m) == text)
            || !HasLetters(form, dictionary, $"/{font.Groups[1].Value}"))
            return false;
        var box = dictionary.Get("/BBox").Items().Select(n => n.ValueKind == JsonValueKind.Number ? n.GetDouble() : 0).ToList();
        return box.Count == 4 && size > 0 && size <= box[3] - box[1] && text.Sum(Width) * size <= box[2] - box[0] - 4;
    }

    /// <summary>Großzügig geschätzt nach Helvetica und Courier, damit nichts Abgeschnittenes durchgeht.</summary>
    private static double Width(char c) => c switch
    {
        'm' or 'w' or 'M' or 'W' or '@' or '%' or '…' or '—' or '™' or '‰' or 'Œ' or 'œ' or 'Æ' or 'æ' => 1.02,
        _ when char.IsUpper(c) || c is '&' => 0.78,
        _ => 0.62,
    };

    /// <summary>Eine übliche Schrift mit allen Buchstaben. Eingebettete enthalten oft nur die bisher gebrauchten.</summary>
    private static bool HasLetters(Form form, JsonElement picture, string name)
    {
        var objects = form.Objects;
        var font = objects.Follow(picture, "/Resources", "/Font", name);
        if (font.ValueKind != JsonValueKind.Object)
            font = objects.Follow(form.Directory, "/DR", "/Font", name);
        return font.Text("/Subtype") is "/Type1" or "/TrueType"
            && font.Text("/BaseFont") is { } family && !family.Contains('+', StringComparison.Ordinal)
            && !family.Contains("Symbol", StringComparison.OrdinalIgnoreCase)
            && !family.Contains("Dingbats", StringComparison.OrdinalIgnoreCase);
    }

    private static string Decode(Match match)
    {
        var bytes = match.Groups[2].Success
            ? Encoding.Latin1.GetString(Convert.FromHexString(match.Groups[2].Value))
            : Escape().Replace(match.Groups[1].Value, m => m.Value[1] switch
            {
                'n' => "\n",
                'r' => "\r",
                't' => "\t",
                'b' => "\b",
                'f' => "\f",
                >= '0' and <= '7' => ((char)(Convert.ToInt32(m.Value[1..], 8) & 0xFF)).ToString(),
                var other => other.ToString(),
            });
        return string.Concat(bytes.Select(b => b is >= '\u0080' and <= '\u009f' ? WinAnsi[b - 0x80] : b));
    }

    private static Form Read(string file)
    {
        var objects = new PdfObjects(file);
        var overview = objects.Load(["trailer"], "--json-key=pages", "--json-key=acroform");
        var catalog = objects.Follow(objects.Get("trailer"), "/Root");
        var directory = objects.Follow(catalog, "/AcroForm");
        var ids = overview.Get("pages").Items().Select(p => p.Text("object")!).ToList();
        objects.Load(ids);

        var lists = ids.Select(id => objects.Get(id).Get("/Annots")).ToList();
        objects.LoadFrom(lists);
        objects.LoadFrom(lists.SelectMany(l => objects.Resolve(l).Items()));
        objects.LoadFrom(lists.SelectMany(l => objects.Resolve(l).Items()).Select(a => objects.Resolve(a).Get("/A")));
        var pages = new List<Page>();
        for (var i = 0; i < ids.Count; i++)
        {
            var page = new Page(i + 1, ids[i], objects.Get(ids[i]), [], []);
            foreach (var source in objects.Resolve(lists[i]).Items())
            {
                if (objects.Resolve(source).Text("/Subtype") == "/Widget")
                    page.Widgets.Add(new Widget(source, objects.Resolve(source)));
                else if (!LeadsToFields(objects, objects.Resolve(source)))
                    page.Others.Add(source);
            }
            pages.Add(page);
        }

        var widgets = pages.SelectMany(p => p.Widgets).ToList();
        objects.LoadFrom(widgets.Select(w => w.Value.Get("/AP")));
        objects.LoadFrom(widgets.Select(w => objects.Resolve(w.Value.Get("/AP")).Get("/N")));
        objects.LoadFrom(widgets.SelectMany(w => objects.Resolve(objects.Resolve(w.Value.Get("/AP")).Get("/N")).Values()));
        foreach (var widget in widgets)
            widget.SetPicture(objects, objects.Resolve(widget.Value.Get("/AP")).Get("/N"));

        var acroForm = overview.Get("acroform");
        var fields = new Dictionary<string, JsonElement>();
        foreach (var field in acroForm.Get("fields").Items())
        {
            if (field.Get("annotation").Text("object") is { } id)
                fields[id] = field;
        }
        var hasXfa = directory.TryGet("/XFA", out _);
        return new Form(
            objects, directory, pages, fields, acroForm.Get("needappearances").ValueKind == JsonValueKind.True,
            // Die Seiten zeigen dann nur "Bitte warten", alles andere steht im XFA.
            hasXfa && (widgets.Count == 0 || catalog.Get("/NeedsRendering").ValueKind == JsonValueKind.True));
    }

    /// <summary>
    /// Auch ein Link kann ein Formular absenden oder Felder verstecken, und dafür verweist er auf sie. Bleiben darf nur,
    /// was das sicher nicht tut.
    /// </summary>
    private static bool LeadsToFields(PdfObjects objects, JsonElement annotation)
        => annotation.TryGet("/AA", out _)
            || (annotation.TryGet("/Parent", out _) && annotation.Text("/Subtype") != "/Popup")
            || (objects.Resolve(annotation.Get("/A")) is { ValueKind: JsonValueKind.Object } action
                && (action.TryGet("/Next", out _)
                    || action.Text("/S") is not ("/URI" or "/GoTo" or "/GoToR" or "/GoToE" or "/Launch" or "/Named")));

    private static string Change(JsonElement page, Action<JsonObject> change)
    {
        var copy = JsonObject.Create(page)!;
        change(copy);
        return copy.ToJsonString();
    }

    private static JsonArray List(IEnumerable<JsonElement> items) => [.. items.Select(i => JsonNode.Parse(i.GetRawText()))];

    private static void Update(string file, IEnumerable<(string Id, string Value)> changes, params string[] arguments)
    {
        var changed = string.Join(',', changes.Select(c => $"\"obj:{c.Id}\":{{\"value\":{c.Value}}}"));
        if (changed.Length == 0)
            return;
        var update = $"{file}.json";
        File.WriteAllText(update, $"{{\"version\":2,\"qpdf\":[{{\"jsonversion\":2}},{{{changed}}}]}}");
        Qpdf.Rewrite(file, [$"--update-from-json={update}", .. arguments]);
        File.Delete(update);
    }

    [GeneratedRegex(@"/([^\s/<>\[\]()]+)\s+([0-9.]+)\s+Tf")]
    private static partial Regex FontAndSize();

    [GeneratedRegex(@"(?:\(((?:[^\\()]|\\.)*)\)|<([0-9a-fA-F]*)>)\s*Tj", RegexOptions.Singleline)]
    private static partial Regex Drawn();

    [GeneratedRegex(@"\\(?:[0-7]{1,3}|.)", RegexOptions.Singleline)]
    private static partial Regex Escape();

    /// <param name="Directory">Das Verzeichnis des Formulars; leer, wenn es keines gibt.</param>
    /// <param name="NeedsDrawing">Die Bilder der Felder fehlen oder sind veraltet, das Programm soll sie selbst zeichnen.</param>
    /// <param name="IsBuiltByViewer">Das Formular entsteht erst im Adobe Reader.</param>
    private sealed record Form(
        PdfObjects Objects, JsonElement Directory, List<Page> Pages, Dictionary<string, JsonElement> Fields, bool NeedsDrawing,
        bool IsBuiltByViewer);

    /// <param name="Others">Was sonst bleiben darf: Links, Notizen, Markierungen.</param>
    private sealed record Page(int Number, string Id, JsonElement Value, List<Widget> Widgets, List<JsonElement> Others);

    /// <summary>Ein Feld, wie es auf einer Seite steht.</summary>
    /// <param name="source">So steht es in der Liste der Seite, meist nur als Verweis.</param>
    private sealed class Widget(JsonElement source, JsonElement value)
    {
        public JsonElement Source { get; } = source;
        public JsonElement Value { get; } = value;
        public string Id { get; } = source.ValueKind == JsonValueKind.String ? source.GetString()! : "";
        public string? State { get; } = value.Text("/AS");
        public List<string> States { get; private set; } = [];
        /// <summary>Der Verweis auf das Bild, das gerade gilt.</summary>
        public string? Picture { get; private set; }

        public bool IsVisible
        {
            get
            {
                var flags = Value.Int("/F");
                return (flags & Hidden) == 0 && ((flags & NoView) == 0 || (flags & Print) != 0);
            }
        }

        public void SetPicture(PdfObjects objects, JsonElement picture)
        {
            var normal = objects.Resolve(picture);
            if (!objects.IsStream(picture) && normal.ValueKind == JsonValueKind.Object)
            {
                States = [.. normal.EnumerateObject().Select(s => s.Name).Where(s => s != "/Off")];
                picture = State is null ? default : normal.Get(State);
            }
            Picture = objects.IsStream(picture) ? picture.GetString() : null;
        }
    }
}
