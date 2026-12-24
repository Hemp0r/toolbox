using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;

namespace Toolbox.Bilder;

/// <summary>Eine Ablehnung, deren Text der Nutzer sieht. Der Vertrag der Toolbox fehlt in diesem Prozess.</summary>
internal sealed class ImageException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// Wandelt genau ein Bild um, von der Standardeingabe zur Standardausgabe, und endet. Läuft in einem eigenen Prozess,
/// gestartet von <see cref="ImageConverter"/>. Hier nichts aus Toolbox.Abstractions verwenden.
/// </summary>
internal static partial class Worker
{
    /// <summary>Das erste Byte der Ausgabe: danach folgt das Bild.</summary>
    public const byte Image = 0;

    /// <summary>Das erste Byte der Ausgabe: danach folgen Status, Zeilenumbruch und Meldung.</summary>
    public const byte Rejection = 1;

    private const int Quality = 90;

    /// <param name="args">Zielformat, ob Metadaten weg sollen, und die Größe der Datei, 0 für unbekannt.</param>
    public static int Main(string[] args)
    {
        if (args is not [var to, var strip, var length] || ImageFormats.FindOutput(to) is not { } output)
        {
            Console.Error.WriteLine("Dieses Programm startet nur die Toolbox.");
            return 2;
        }

        PreferToDie();
        using var stdout = Console.OpenStandardOutput();
        try
        {
            var data = Read(int.Parse(length, CultureInfo.InvariantCulture));
            Convert(data, output, bool.Parse(strip), new ImageOutput(stdout));
        }
        catch (ImageException ex)
        {
            stdout.WriteByte(Rejection);
            stdout.Write(Encoding.UTF8.GetBytes($"{ex.Status}\n{ex.Message}"));
        }
        return 0;
    }

    /// <summary>Reicht der Speicher des Containers nicht, soll Linux diesen Prozess beenden und nicht die Toolbox.</summary>
    private static void PreferToDie()
    {
        if (OperatingSystem.IsLinux())
            File.WriteAllText("/proc/self/oom_score_adj", "1000");
    }

    private static ArraySegment<byte> Read(int length)
    {
        using var stdin = Console.OpenStandardInput();
        // Mit bekannter Größe wächst der Puffer nicht, und es bleibt keine halb so große Kopie liegen.
        var buffer = new MemoryStream(length);
        stdin.CopyTo(buffer);
        return new ArraySegment<byte>(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void Convert(ArraySegment<byte> data, OutputFormat output, bool stripMetadata, Stream result)
    {
        if (data.Count == 0)
            throw new ImageException("Die Datei ist leer.");
        if (ImageFormats.Detect(data) is not { } format)
            throw new ImageException(
                $"Dieses Format geht nicht. Möglich sind: {string.Join(", ", ImageFormats.InputNames)}.", 415);
        if (format is MagickFormat.Heic or MagickFormat.Avif && !HeifFile.IsComplete(data))
            throw Damaged();

        // Auslagern ginge nur nach /tmp, und das ist im Container auch Arbeitsspeicher und zu klein.
        ResourceLimits.Disk = 0;
        ResourceLimits.Memory = 450_000_000;
        ResourceLimits.Area = ImageConverter.MaxPixels * 2UL;
        ResourceLimits.Thread = (ulong)Math.Clamp(Environment.ProcessorCount, 1, 4);
        try
        {
            var settings = new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = 1 };
            using var image = new MagickImage();
            // Abgeschnittene Bilder meldet ImageMagick teils nur als Warnung und füllt den Rest grau auf.
            var damaged = false;
            image.Warning += (_, e) => damaged |= e.Exception is MagickCorruptImageWarningException;

            image.Ping(data.Array!, 0, (uint)data.Count, settings);
            if ((long)image.Width * image.Height > ImageConverter.MaxPixels)
                throw new ImageException(
                    $"Das Bild hat zu viele Pixel ({image.Width} × {image.Height}). Erlaubt sind 50 Megapixel.");
            if (Math.Max(image.Width, image.Height) > output.MaxSide)
                throw new ImageException(
                    $"Für dieses Zielformat ist das Bild zu lang ({image.Width} × {image.Height}). "
                    + $"Erlaubt sind {output.MaxSide} Pixel je Seite; mit PNG geht es.");

            image.Read(data.Array!, 0, (uint)data.Count, settings);
            if (damaged)
                throw Damaged();

            Prepare(image, output, stripMetadata);
            // Was das Lesen übrig lässt, fehlte sonst beim Schreiben.
            FreeMemory.Release();
            image.Write(result, output.Format);
        }
        catch (MagickResourceLimitErrorException)
        {
            throw new ImageException("Das Bild braucht zu viel Speicher.");
        }
        catch (MagickException)
        {
            throw Damaged();
        }
    }

    private static void Prepare(MagickImage image, OutputFormat output, bool stripMetadata)
    {
        image.AutoOrient();
        // Druckfarben zeigt kaum ein Programm richtig an, und PNG und WebP kennen sie gar nicht.
        if (image.ColorSpace == ColorSpace.CMYK)
            image.TransformColorSpace(ColorProfiles.USWebCoatedSWOP, ColorProfiles.SRGB);
        if (output.Format == MagickFormat.Jpeg && image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }

        if (stripMetadata)
            Strip(image);
        else
            ResetOrientation(image);
        image.Quality = Quality;
        // Sonst stünde die Uhrzeit des Servers im PNG. Ersetzt auch die Liste, die "Strip" setzt: mit der fehlte dort
        // das Farbprofil.
        image.SetArtifact("png:exclude-chunk", "date,tIME");
        // Beides spart viel Speicher: bei 48 Megapixeln 290 MB bei JPEG, das dafür rund 4 % größer wird, und 460 MB
        // bei WebP.
        image.Settings.SetDefine(MagickFormat.Jpeg, "optimize-coding", "false");
        image.Settings.SetDefine(MagickFormat.WebP, "low-memory", "true");
        if (output.Format == MagickFormat.Png)
            // Für PNG ist "Quality" die Kompression: 75 ist der übliche Weg, 90 nur langsamer.
            image.Quality = 75;
    }

    private static void Strip(MagickImage image)
    {
        var colors = image.GetColorProfile();
        image.Strip();
        // Die EXIF-Werte, auch der GPS-Ort, stehen zusätzlich hier, und in PNG schreibt ImageMagick sie als Text.
        foreach (var name in image.AttributeNames.ToList())
            image.RemoveAttribute(name);
        // Ohne das Farbprofil stimmen die Farben nicht, vor allem bei Fotos vom iPhone.
        if (colors is not null)
            image.SetProfile(colors);
    }

    /// <summary>Gedreht ist das Bild schon. Bliebe die alte Angabe stehen, drehten es Programme noch einmal.</summary>
    private static void ResetOrientation(MagickImage image)
    {
        if (image.GetExifProfile() is { } exif)
        {
            exif.SetValue(ExifTag.Orientation, (ushort)1);
            // Die Vorschau darin wäre noch ungedreht.
            exif.RemoveThumbnail();
            image.SetProfile(exif);
        }
        if (image.GetXmpProfile()?.ToByteArray() is { } xmp)
        {
            var text = Encoding.UTF8.GetString(xmp);
            var fixedText = XmpOrientation().Replace(text, "${before}1");
            if (fixedText != text)
                image.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(fixedText)));
        }
    }

    [GeneratedRegex("""(?<before>tiff:Orientation(?:\s*=\s*["']|>\s*))[2-8]""")]
    private static partial Regex XmpOrientation();

    private static ImageException Damaged() => new("Die Datei ist beschädigt oder unvollständig.");

    /// <summary>
    /// Reicht das Bild gleich weiter, statt es erst ganz zu sammeln. Scheitert danach noch etwas, endet der Prozess
    /// mit einem Fehler, und die Toolbox bricht die Antwort ab.
    /// </summary>
    private sealed class ImageOutput(Stream stdout) : Stream
    {
        private bool _started;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_started)
                stdout.WriteByte(Image);
            _started = true;
            stdout.Write(buffer, offset, count);
        }

        public override void Flush() => stdout.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
