using System.Globalization;
using System.IO.Compression;
using Toolbox.Worker;

namespace Toolbox.Dokumente;

/// <summary>
/// Erledigt genau eine Aufgabe, von der Standardeingabe zur Standardausgabe, und endet. Läuft in einem eigenen Prozess,
/// gestartet über <see cref="DokumenteModule"/>. Hier nichts aus Toolbox.Abstractions verwenden.
/// </summary>
internal static class Worker
{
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
            default:
                throw new ArgumentException("Diese Aufgabe gibt es nicht.");
        }
    });

    private static void Merge(ArraySegment<byte> data, int[] sizes, Stream result)
    {
        if (sizes.Sum(size => (long)size) != data.Count)
            throw new WorkerException("Die Größen in „sizes“ passen nicht zum Inhalt der Anfrage.");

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
        Check(pages, Save(data).Pages);
        Qpdf.Write(result, Only(pages));
    }

    private static void Split(ArraySegment<byte> data, Stream result)
    {
        var (count, damaged) = Save(data);
        if (count > PdfLimits.MaxSplitPages)
            throw new WorkerException(
                $"Mehr als {PdfLimits.MaxSplitPages} Seiten lassen sich nicht einzeln trennen.");

        // Sonst reparierte qpdf für jede Seite wieder das ganze PDF; bei 500 dauerte das Minuten.
        if (damaged)
            Repair();

        // Ohne "using": Nach einem Fehler schriebe es noch das Ende des ZIPs. Scheitert schon die erste Seite, bekäme
        // der Nutzer dann statt der Meldung eine abgebrochene Antwort.
        var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true);
        for (var number = 1; number <= count; number++)
        {
            // Unkomprimiert könnten manche Programme das ZIP nicht lesen, weil die Größe erst hinter der Seite steht.
            var page = zip.CreateEntry(
                string.Create(CultureInfo.InvariantCulture, $"seite-{number:000}.pdf"), CompressionLevel.Fastest).Open();
            // Jede Seite einzeln und gleich weiter: Für alle zusammen reicht der Platz in /tmp nicht.
            Qpdf.Write(page, Only(PageRange.Parse(number.ToString(CultureInfo.InvariantCulture))!));
            page.Dispose();
        }
        zip.Dispose();
    }

    private static void Repair()
    {
        var repaired = FileName(2);
        using (var target = File.Create(repaired))
            Qpdf.Write(target, FileName(1));
        // Beide zugleich haben in /tmp gerade noch Platz, mehr nicht.
        File.Move(repaired, FileName(1), overwrite: true);
    }

    private static void Rotate(ArraySegment<byte> data, string angle, PageRange? pages, Stream result)
    {
        var (count, _) = Save(data);
        if (pages is not null)
            Check(pages, count);
        // Mit "+" zählt es zur Drehung dazu, die eine Seite schon hat.
        Qpdf.Write(result, FileName(1), $"--rotate=+{angle}:{pages?.Distinct().ToString() ?? "1-z"}");
    }

    private static void Compress(ArraySegment<byte> data, Stream result)
    {
        Save(data);
        Qpdf.Write(
            result, FileName(1), "--object-streams=generate", "--recompress-flate", "--compression-level=9",
            // Betrifft nur Bilder, die noch nicht als JPEG gespeichert sind. Bei der Vorgabe von 75 sieht man an
            // Bildschirmfotos einen Unterschied.
            "--optimize-images", "--jpeg-quality=90");
    }

    /// <summary>
    /// Beginnt mit einem leeren Dokument. Sonst blieben Lesezeichen und anderes, was zu den weggelassenen Seiten gehört.
    /// </summary>
    private static string[] Only(PageRange pages) => ["--empty", "--pages", FileName(1), pages.ToString(), "--"];

    private static void Check(PageRange pages, int count)
    {
        if (pages.Last > count)
            throw new WorkerException($"Das PDF hat nur {count} {(count == 1 ? "Seite" : "Seiten")}.");
    }

    /// <summary>
    /// Legt ein PDF für qpdf ab und lehnt es ab, wenn damit nichts geht. Alles vor dem ersten Byte des Ergebnisses,
    /// danach sähe der Nutzer den Grund nicht mehr.
    /// </summary>
    /// <param name="single">Bei mehreren sagt die Meldung, welches gemeint ist.</param>
    /// <returns>Die Zahl der Seiten, und ob qpdf das PDF erst reparieren muss.</returns>
    private static (int Pages, bool Damaged) Save(ArraySegment<byte> data, int number = 1, bool single = true)
    {
        var (theFile, thePdf) = single ? ("Die Datei", "Das PDF") : ($"Die {number}. Datei", $"Das {number}. PDF");
        if (data.Count == 0)
            throw new WorkerException($"{theFile} ist leer.");
        // Vor dem eigentlichen Anfang darf noch etwas stehen, das nehmen auch andere Programme hin.
        if (data.AsSpan(0, Math.Min(data.Count, 1024)).IndexOf("%PDF-"u8) < 0)
            throw new WorkerException($"{theFile} ist kein PDF.", 415);

        var file = FileName(number);
        using (var target = File.Create(file))
            target.Write(data);

        // Auch ohne nötiges Passwort: qpdf nähme die Sperre für das Bearbeiten sonst stillschweigend weg.
        var (code, _, _) = Qpdf.Ask("--is-encrypted", file);
        if (code == 0)
            throw new WorkerException($"{thePdf} ist geschützt.");
        if (code != Qpdf.Failed)
            throw Qpdf.Unexpected(code);

        var (counted, answer, errors) = Qpdf.Ask("--show-npages", file);
        if (counted is 0 or Qpdf.Repaired && int.TryParse(answer, CultureInfo.InvariantCulture, out var pages) && pages > 0)
            return (pages, counted == Qpdf.Repaired);
        // Manche Arten von Schutz kennt qpdf nicht und meldet sie nur als Fehler.
        if (errors.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
            throw new WorkerException($"{thePdf} ist geschützt.");
        if (counted is 0 or Qpdf.Repaired or Qpdf.Failed)
            throw new WorkerException($"{thePdf} ist beschädigt.");
        throw Qpdf.Unexpected(counted);
    }

    /// <summary>Der Ordner gehört nur dieser Aufgabe und verschwindet mit ihr.</summary>
    private static string FileName(int number)
        => Path.Combine(Path.GetTempPath(), string.Create(CultureInfo.InvariantCulture, $"{number}.pdf"));
}
