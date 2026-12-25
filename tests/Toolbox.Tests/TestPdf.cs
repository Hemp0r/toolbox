using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Toolbox.Tests;

/// <summary>Baut kleine PDFs und sieht mit qpdf nach, was herauskam. Seiten erkennt man an ihrer Breite.</summary>
internal static class TestPdf
{
    public sealed record Page(int Width, int Rotate);

    private static string Qpdf
        => new[] { "/usr/bin/qpdf", "/opt/homebrew/bin/qpdf", "/usr/local/bin/qpdf" }.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("qpdf fehlt. Am Mac: brew install qpdf");

    /// <summary>Ein PDF ohne jede Kompression mit einer Seite je Breite.</summary>
    /// <param name="textLines">So viele Zeilen Text stehen auf jeder Seite.</param>
    public static byte[] Create(int[] widths, int rotate = 0, int textLines = 1)
    {
        var objects = new List<string>
        {
            "<</Type/Catalog/Pages 2 0 R>>",
            $"<</Type/Pages/Kids[{string.Join(' ', widths.Select((_, i) => $"{4 + 2 * i} 0 R"))}]/Count {widths.Length}>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        };
        foreach (var width in widths)
        {
            var text = $"BT /F 12 Tf 10 400 Td 14 TL {string.Concat(Enumerable.Repeat($"(Breite {width}) Tj T* ", textLines))}ET";
            objects.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {width} 500]{(rotate == 0 ? "" : $"/Rotate {rotate}")}"
                + $"/Resources<</Font<</F 3 0 R>>>>/Contents {objects.Count + 2} 0 R>>");
            objects.Add(Stream(text));
        }
        return Build(objects);
    }

    /// <summary>
    /// Zwei Seiten, 200 und 300 breit. Auf der ersten steht ein ausgefülltes Formularfeld, auf die zweite zeigt ein
    /// Lesezeichen mit dem Titel "Nur zu Seite 2".
    /// </summary>
    public static byte[] CreateForm() => Build(
    [
        "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R]/DA(/Helv 0 Tf)>>/Outlines 5 0 R>>",
        "<</Type/Pages/Kids[3 0 R 7 0 R]/Count 2>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Resources<<>>/Annots[4 0 R]>>",
        "<</Type/Annot/Subtype/Widget/FT/Tx/T(name)/V(Anna)/Rect[10 10 90 30]/P 3 0 R/AP<</N 8 0 R>>>>",
        "<</Type/Outlines/First 6 0 R/Last 6 0 R/Count 1>>",
        "<</Title(Nur zu Seite 2)/Parent 5 0 R/Dest[7 0 R/Fit]>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<<>>>>",
        "<</Type/XObject/Subtype/Form/BBox[0 0 80 20]/Length 0>>\nstream\n\nendstream",
    ]);

    /// <summary>Ein Feld für <see cref="CreateSharedForm"/>.</summary>
    /// <param name="Appearance">So steht es fertig auf der Seite; null, wenn das erst das Programm zeichnen soll.</param>
    /// <param name="Rest">Alles Übrige, etwa "/FT/Tx/V(Text)".</param>
    public sealed record Field(string? Appearance, string Rest);

    /// <summary>
    /// Zwei Seiten, 200 und 300 breit, mit Feldern unter einem gemeinsamen Oberfeld. Auf der zweiten steht
    /// "GEHEIM4711". Auf der ersten steht <paramref name="field"/>, dazu ein Link und eine Notiz mit eigenem Bild.
    /// </summary>
    /// <param name="form">Kommt in das Verzeichnis des Formulars, etwa "/NeedAppearances true".</param>
    /// <param name="font">Die Schrift der Felder.</param>
    public static byte[] CreateSharedForm(
        Field field, string form = "", string font = "/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding", string catalog = "",
        Field? secret = null, string acroForm = "AcroForm")
    {
        static string Drawn(string text) => $"<</Type/XObject/Subtype/Form/BBox[0 0 160 20]/Resources<</Font<</Helv 5 0 R>>>>"
            + $"/Length {text.Length}>>\nstream\n{text}\nendstream";
        static string Text(string? text) => Drawn($"/Tx BMC q BT /Helv 10 Tf 2 5 Td ({text}) Tj ET Q EMC");
        static string Widget(int page, Field value, int drawn) => $"<</Type/Annot/Subtype/Widget/T(feld{page})/Parent 6 0 R/P {page + 2} 0 R"
            + $"{(value.Rest.Contains("/F ") ? "" : "/F 4")}/Rect[10 20 170 40]{(value.Appearance is null || value.Rest.Contains("/AP") ? "" : $"/AP<</N {drawn} 0 R>>")}{value.Rest}>>";

        secret ??= new Field("GEHEIM4711", "/FT/Tx/V(GEHEIM4711)");
        return Build(
        [
            $"<</Type/Catalog/Pages 2 0 R{catalog}/{acroForm}<</Fields[6 0 R]/DA(/Helv 10 Tf 0 g)/DR<</Font<</Helv 5 0 R>>>>{form}>>>>",
            "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Resources<<>>/Annots[7 0 R 11 0 R"
                + "<</Type/Annot/Subtype/Link/Rect[0 0 5 5]/A<</S/URI/URI(http://link.example)>>>>]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<<>>/Annots[8 0 R]>>",
            $"<</Type/Font{font}>>",
            "<</T(oben)/Kids[7 0 R 8 0 R]>>",
            Widget(1, field, 9),
            Widget(2, secret, 10),
            Text(field.Appearance),
            Text(secret.Appearance),
            "<</Type/Annot/Subtype/Text/Rect[90 90 99 99]/Contents(Eine Notiz)/F 4/AP<</N 12 0 R>>>>",
            Drawn("0 0 5 5 re f"),
        ]);
    }

    /// <summary>Eine Seite mit einem Bild aus Rauschen, das sich nicht komprimieren lässt.</summary>
    public static byte[] CreateLarge(int size)
    {
        var noise = new byte[size / 1000 * 1000];
        new Random(1).NextBytes(noise);
        return Image(noise, 1000, "DeviceGray");
    }

    /// <summary>300 mal 300 Punkte Farbverlauf. Als JPEG wären sie viel kleiner, aber nicht mehr dieselben.</summary>
    public static byte[] Gradient()
        => [.. Enumerable.Range(0, 300 * 300).SelectMany(i => new[] { (byte)(i % 300 / 2), (byte)(i / 300 / 2), (byte)(i % 7) })];

    /// <summary>Eine Seite mit einem Bild.</summary>
    public static byte[] Image(byte[] pixels, int width, string colors) => Build(
    [
        "<</Type/Catalog/Pages 2 0 R>>",
        "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 101 500]/Resources<</XObject<</I 5 0 R>>>>/Contents 4 0 R>>",
        Stream("101 0 0 500 0 0 cm /I Do"),
        $"<</Type/XObject/Subtype/Image/Width {width}/Height {pixels.Length / width / (colors == "DeviceRGB" ? 3 : 1)}"
            + $"/ColorSpace/{colors}/BitsPerComponent 8/Length {pixels.Length}>>\nstream\n{Encoding.Latin1.GetString(pixels)}\nendstream",
    ]);

    /// <param name="password">Leer: Es öffnet sich ohne Passwort, nur Bearbeiten ist gesperrt.</param>
    public static byte[] Protect(byte[] pdf, string password)
        => Run(pdf, "--encrypt", $"--user-password={password}", "--owner-password=besitzer", "--bits=256", "--modify=none", "--");

    /// <summary>Die Querverweise zeigen ins Leere, sonst ist alles da.</summary>
    public static byte[] Damage(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        return Encoding.Latin1.GetBytes(text.Replace("startxref\n", "startxref\n9"));
    }

    /// <summary>Das Ende fehlt, wie nach einem abgebrochenen Download.</summary>
    public static byte[] Truncate(byte[] pdf, int percent) => pdf[..(pdf.Length * percent / 100)];

    /// <summary>Wie fürs Web gespeichert: Dann stehen die Querverweise vorne und überstehen ein fehlendes Ende.</summary>
    public static byte[] Linearize(byte[] pdf) => Run(pdf, "--linearize");

    /// <summary>Die zweite Seite ist nur noch dem Verzeichnis nach da.</summary>
    public static byte[] LosePage(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("\n6 0 obj\n<</Type/Page/", text);
        return Encoding.Latin1.GetBytes(text.Replace("\n6 0 obj\n", "\nXXXXXXX\n"));
    }

    /// <summary>qpdf liest das noch, schreibt danach aber ein PDF, das kein Programm öffnet.</summary>
    public static byte[] LoseSize(byte[] pdf)
        => Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(pdf).Replace("<</Size ", "<</Saiz "));

    /// <summary>Prüft das PDF und nennt seine Seiten in ihrer Reihenfolge.</summary>
    public static List<Page> Pages(byte[] pdf)
    {
        Run(pdf, "--check");
        using var json = Json(pdf);
        var objects = json.RootElement.GetProperty("qpdf")[1];
        return [.. json.RootElement.GetProperty("pages").EnumerateArray().Select(page =>
        {
            var value = objects.GetProperty($"obj:{page.GetProperty("object").GetString()}").GetProperty("value");
            return new Page(
                value.GetProperty("/MediaBox")[2].GetInt32(),
                value.TryGetProperty("/Rotate", out var rotate) ? rotate.GetInt32() : 0);
        })];
    }

    public static int[] Widths(byte[] pdf) => [.. Pages(pdf).Select(p => p.Width)];

    /// <summary>Name und Inhalt der Formularfelder.</summary>
    public static List<string> Fields(byte[] pdf)
    {
        using var json = Json(pdf);
        return [.. json.RootElement.GetProperty("acroform").GetProperty("fields").EnumerateArray()
            .Select(f => $"{f.GetProperty("fullname").GetString()}={f.GetProperty("value").GetString()}")];
    }

    /// <summary>Was von den Anmerkungen der ersten Seite noch als solche da ist.</summary>
    public static string[] Annotations(byte[] pdf)
    {
        using var json = Json(pdf);
        var objects = json.RootElement.GetProperty("qpdf")[1];
        JsonElement Object(JsonElement value) => value.ValueKind == JsonValueKind.String
            ? objects.GetProperty($"obj:{value.GetString()}").GetProperty("value") : value;
        var page = Object(json.RootElement.GetProperty("pages")[0].GetProperty("object"));
        return page.TryGetProperty("/Annots", out var all)
            ? [.. Object(all).EnumerateArray().Select(a => Object(a).GetProperty("/Subtype").GetString()!)]
            : [];
    }

    /// <summary>Alles, was im PDF steht, lesbar und ohne Kompression.</summary>
    public static string Unpacked(byte[] pdf) => Encoding.Latin1.GetString(Run(pdf, "--qdf"));

    private static JsonDocument Json(byte[] pdf)
        => JsonDocument.Parse(Run(pdf, "--json=2", "--json-key=qpdf", "--json-key=pages", "--json-key=acroform"));

    private static byte[] Run(byte[] pdf, params string[] arguments)
    {
        var folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        try
        {
            var file = Path.Combine(folder, "ein.pdf");
            File.WriteAllBytes(file, pdf);
            var start = new ProcessStartInfo(Qpdf) { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(file);
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            if (arguments is ["--qdf" or "--encrypt" or "--linearize", ..])
                start.ArgumentList.Add("-");
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"qpdf: {errors.Result}");
            return output.ToArray();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Stream(string content) => $"<</Length {content.Length}>>\nstream\n{content}\nendstream";

    private static byte[] Build(List<string> objects)
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var content in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{content}\nendobj\n");
        }
        var table = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:0000000000} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture,
            $"trailer\n<</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
