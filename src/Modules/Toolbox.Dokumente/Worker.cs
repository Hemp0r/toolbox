using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Toolbox.Worker;

namespace Toolbox.Dokumente;

/// <summary>
/// Erledigt genau eine Aufgabe, von der Standardeingabe zur Standardausgabe, und endet. Läuft in einem eigenen Prozess,
/// gestartet über <see cref="DokumenteModule"/>. Hier nichts aus Toolbox.Abstractions verwenden.
/// </summary>
internal static class Worker
{
    private const int PagesAtOnce = 25;

    /// <param name="args">Die Aufgabe, was sie braucht, und was <see cref="WorkerProgram"/> selbst braucht.</param>
    public static int Main(string[] args) => WorkerProgram.Run(args, (own, data, result) =>
    {
        switch (own)
        {
            case ["merge", var sizes]:
                Merge(data, PdfLimits.ParseSizes(sizes)!, result);
                break;
            case ["pages", var pages]:
                Extract(data, PageRange.Parse(pages)!, result);
                break;
            case ["split"]:
                Split(data, result);
                break;
            case ["rotate", var angle, .. var pages]:
                Rotate(data, angle, pages is [var some] ? PageRange.Parse(some) : null, result);
                break;
            case ["compress"]:
                Compress(data, result);
                break;
            case ["metadata"]:
                ReadMetadata(data, result);
                break;
            case ["remove", var type]:
                RemoveMetadata(data, type, result);
                break;
            default:
                throw new ArgumentException("This task does not exist.");
        }
    });

    private static void Merge(ArraySegment<byte> data, int[] sizes, Stream result)
    {
        if (sizes.Sum(size => (long)size) != data.Count)
            throw new WorkerException(T($"The sizes in “sizes” do not match the content of the request."));

        // Vom ersten bleiben so auch Titel und Lesezeichen. Die der übrigen übernimmt qpdf nicht.
        var arguments = new List<string> { FileName(1), "--pages" };
        var start = 0;
        for (var i = 0; i < sizes.Length; i++)
        {
            Save(data.Slice(start, sizes[i]), i + 1, single: false);
            start += sizes[i];
            arguments.AddRange([i == 0 ? "." : FileName(i + 1), "1-z"]);
        }
        Qpdf.Write(result, [.. arguments, "--"]);
    }

    private static void Extract(ArraySegment<byte> data, PageRange pages, Stream result)
    {
        Check(pages, Save(data));
        Flatten(pages);
        Qpdf.Write(result, Only(FileName(1), pages));
    }

    private static void Split(ArraySegment<byte> data, Stream result)
    {
        var count = Save(data);
        if (count > PdfLimits.MaxSplitPages)
            throw new WorkerException(
                T($"More than {PdfLimits.MaxSplitPages} pages cannot be split into single pages."));

        Flatten(null);
        // Ohne "using": Nach einem Fehler schriebe es noch das Ende des ZIPs. Scheitert schon die erste Seite, bekäme
        // der Nutzer dann statt der Meldung eine abgebrochene Antwort.
        var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true);
        for (var first = 1; first <= count; first += PagesAtOnce)
        {
            // Erst ein Stück, daraus die Seiten: Sonst läse qpdf für jede Seite wieder das ganze PDF. Größer als das ganze
            // wird ein Stück nicht, in /tmp haben beide Platz.
            var last = Math.Min(first + PagesAtOnce - 1, count);
            var part = FileName(2);
            using (var target = File.Create(part))
                Qpdf.Write(target, Only(FileName(1), Range(first, last)));
            for (var number = first; number <= last; number++)
            {
                // Unkomprimiert könnten manche Programme das ZIP nicht lesen, weil die Größe erst hinter der Seite steht.
                var page = zip.CreateEntry(
                    T($"page-{number:000}.pdf").ToString(), CompressionLevel.Fastest).Open();
                // Jede Seite einzeln und gleich weiter: Für alle zusammen reicht der Platz in /tmp nicht.
                Qpdf.Write(page, Only(part, Range(number - first + 1, number - first + 1)));
                page.Dispose();
            }
        }
        zip.Dispose();
    }

    private static void Rotate(ArraySegment<byte> data, string angle, PageRange? pages, Stream result)
    {
        var count = Save(data);
        if (pages is not null)
            Check(pages, count);
        // Mit "+" zählt es zur Drehung dazu, die eine Seite schon hat.
        Qpdf.Write(result, FileName(1), $"--rotate=+{angle}:{pages?.Distinct().ToString() ?? "1-z"}");
    }

    private static void Compress(ArraySegment<byte> data, Stream result)
    {
        Save(data);
        // Ohne "--optimize-images": Das speichert Bilder als JPEG mit halber Auflösung der Farben, bei jeder Qualität. An
        // dünner farbiger Schrift in Bildschirmfotos sieht man das.
        Qpdf.Write(result, FileName(1), "--object-streams=generate", "--recompress-flate", "--compression-level=9");
    }

    private static void ReadMetadata(ArraySegment<byte> data, Stream result)
    {
        DocumentMetadata metadata;
        if (IsPdf(data))
        {
            // Beim Reparieren fallen Reste schon weg, die in der Datei des Nutzers noch stehen.
            var leftovers = 0;
            Save(data, beforeRepair: () => leftovers = PdfScan.Run(FileName(1)).Leftovers);
            metadata = PdfMetadata.Read(FileName(1), data, leftovers);
        }
        else if (data.Count == 0 || IsZip(data) || DocxMetadata.IsProtected(data))
        {
            try
            {
                metadata = DocxMetadata.Read(Docx(data));
            }
            catch (WorkerException ex) when (ex.Status == 415)
            {
                throw NeitherNor();
            }
        }
        else
        {
            throw NeitherNor();
        }
        JsonSerializer.Serialize(result, metadata, JsonSerializerOptions.Web);
    }

    private static WorkerException NeitherNor() => new(T($"The file is neither a PDF nor a DOCX."), 415);

    private static void RemoveMetadata(ArraySegment<byte> data, string type, Stream result)
    {
        if (type == "docx")
        {
            result.Write(DocxMetadata.Remove(Docx(data)) ?? throw Incomplete());
            return;
        }
        if (data.Count > 0 && !IsPdf(data))
            throw new WorkerException(T($"The file is not a PDF."), 415);
        var pages = Save(data);
        if (!PdfMetadata.Remove(FileName(1), pages))
            throw Incomplete();
        using var clean = File.OpenRead(FileName(1));
        clean.CopyTo(result);
    }

    private static WorkerException Incomplete() => new(T($"The metadata could not be removed completely."), 500);

    private static ArraySegment<byte> Docx(ArraySegment<byte> data)
        => data.Count == 0 ? throw new WorkerException(T($"The file is empty."))
            : DocxMetadata.IsProtected(data) ? throw new WorkerException(T($"The document is protected."))
            : IsZip(data) ? data
            : throw new WorkerException(DocxMetadata.NoDocx, 415);

    private static bool IsZip(ReadOnlySpan<byte> data) => data.StartsWith("PK\x03\x04"u8);

    // Vor dem eigentlichen Anfang darf noch etwas stehen, das nehmen auch andere Programme hin.
    private static bool IsPdf(ReadOnlySpan<byte> data)
        => !IsZip(data) && data[..Math.Min(data.Length, 1024)].IndexOf("%PDF-"u8) >= 0;

    /// <summary>
    /// Beginnt mit einem leeren Dokument. Sonst blieben Lesezeichen und anderes, was zu den weggelassenen Seiten gehört.
    /// </summary>
    private static string[] Only(string file, PageRange pages) => ["--empty", "--pages", file, pages.ToString(), "--"];

    private static PageRange Range(int from, int to)
        => PageRange.Parse(string.Create(CultureInfo.InvariantCulture, $"{from}-{to}"))!;

    private static void Flatten(PageRange? pages)
    {
        if (!FormFields.Flatten(FileName(1), pages))
            throw new WorkerException(T($"The form cannot be split without losing input. Save it as a new PDF with “Print” first."));
    }

    private static void Check(PageRange pages, int count)
    {
        if (pages.Last > count)
            throw new WorkerException(count == 1 ? T($"The PDF has only 1 page.") : T($"The PDF has only {count} pages."));
    }

    /// <summary>
    /// Legt ein PDF für qpdf ab und lehnt es ab, wenn damit nichts geht. Alles vor dem ersten Byte des Ergebnisses,
    /// danach sähe der Nutzer den Grund nicht mehr.
    /// </summary>
    /// <param name="single">Bei mehreren sagt die Meldung, welches gemeint ist.</param>
    /// <returns>Die Zahl der Seiten.</returns>
    private static int Save(ArraySegment<byte> data, int number = 1, bool single = true, Action? beforeRepair = null)
    {
        var isProtected = single ? T($"The PDF is protected.") : T($"PDF {number} is protected.");
        if (data.Count == 0)
            throw new WorkerException(single ? T($"The file is empty.") : T($"File {number} is empty."));
        if (!IsPdf(data))
            throw new WorkerException(single ? T($"The file is not a PDF.") : T($"File {number} is not a PDF."), 415);

        var file = FileName(number);
        using (var target = File.Create(file))
            target.Write(data);

        // Auch ohne nötiges Passwort: qpdf nähme die Sperre für das Bearbeiten sonst stillschweigend weg.
        var (code, _, _) = Qpdf.Ask("--is-encrypted", file);
        if (code == 0)
            throw new WorkerException(isProtected);
        if (code != Qpdf.Failed)
            throw Qpdf.Unexpected(code);

        var (state, _, errors) = Qpdf.Ask("--show-npages", file);
        // Manche Arten von Schutz kennt qpdf nicht und meldet sie nur als Fehler.
        if (state == Qpdf.Failed && errors.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
            throw new WorkerException(isProtected);
        if (state is not (0 or Qpdf.Repaired or Qpdf.Failed))
            throw Qpdf.Unexpected(state);

        var pages = state == Qpdf.Failed ? 0 : CountPages(file);
        if (pages > 0 && state == Qpdf.Repaired)
            beforeRepair?.Invoke();
        if (pages == 0 || (state == Qpdf.Repaired && !(HasEnd(data) && Repair(file))))
            throw new WorkerException(single ? T($"The PDF is damaged.") : T($"PDF {number} is damaged."));
        return pages;
    }

    /// <returns>0, wenn eine Seite fehlt: qpdf ließe sie sonst einfach weg.</returns>
    private static int CountPages(string file)
    {
        var (code, answer, errors) = Qpdf.Ask("--show-pages", file);
        return code is 0 or Qpdf.Repaired && !errors.Contains("Pages tree includes", StringComparison.Ordinal)
            ? answer.Split('\n').Count(line => line.StartsWith("page ", StringComparison.Ordinal))
            : 0;
    }

    /// <summary>Fehlt das Ende, etwa nach einem abgebrochenen Download, fehlt auch Inhalt. Das meldet qpdf nicht.</summary>
    private static bool HasEnd(ReadOnlySpan<byte> data)
        => data[Math.Max(0, data.Length - 1024)..].IndexOf("%%EOF"u8) >= 0;

    /// <summary>
    /// Ersetzt ein beschädigtes PDF durch ein heiles. Sonst reparierte qpdf es bei jedem Aufruf neu, beim Trennen für jede
    /// Seite, und schriebe womöglich eines, das kein Programm öffnet.
    /// </summary>
    /// <returns>Ob es danach heil ist.</returns>
    private static bool Repair(string file)
    {
        Qpdf.Rewrite(file);
        return Qpdf.Ask("--show-npages", file).Code == 0;
    }

    /// <summary>Der Ordner gehört nur dieser Aufgabe und verschwindet mit ihr.</summary>
    private static string FileName(int number)
        => Path.Combine(Path.GetTempPath(), string.Create(CultureInfo.InvariantCulture, $"{number}.pdf"));
}
