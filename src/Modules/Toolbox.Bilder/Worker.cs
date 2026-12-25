using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;
using Toolbox.Worker;

namespace Toolbox.Bilder;

/// <summary>
/// Wandelt genau ein Bild um, von der Standardeingabe zur Standardausgabe, und endet. Läuft in einem eigenen Prozess,
/// gestartet über <see cref="ImageConverter"/>. Hier nichts aus Toolbox.Abstractions verwenden.
/// </summary>
internal static partial class Worker
{
    private const int Quality = 90;

    /// <param name="args">Zielformat, ob Metadaten weg sollen, und was <see cref="WorkerProgram"/> selbst braucht.</param>
    public static int Main(string[] args)
        => WorkerProgram.Run(args, (own, data, result)
            => Convert(data, ImageFormats.FindOutput(own[0])!, bool.Parse(own[1]), result));

    private static void Convert(ArraySegment<byte> data, OutputFormat output, bool stripMetadata, Stream result)
    {
        if (data.Count == 0)
            throw new WorkerException("Die Datei ist leer.");
        if (ImageFormats.Detect(data) is not { } format)
            throw new WorkerException(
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
                throw new WorkerException(
                    $"Das Bild hat zu viele Pixel ({image.Width} × {image.Height}). Erlaubt sind 50 Megapixel.");
            if (Math.Max(image.Width, image.Height) > output.MaxSide)
                throw new WorkerException(
                    $"Für dieses Zielformat ist das Bild zu lang ({image.Width} × {image.Height}). "
                    + $"Erlaubt sind {output.MaxSide} Pixel je Seite; mit PNG geht es.");

            image.Read(data.Array!, 0, (uint)data.Count, settings);
            if (damaged)
                throw Damaged();

            Prepare(image, output, stripMetadata);
            // Was das Lesen übrig lässt, fehlte sonst beim Schreiben.
            WorkerProgram.ReleaseMemory();
            image.Write(result, output.Format);
        }
        catch (MagickResourceLimitErrorException)
        {
            throw new WorkerException("Das Bild braucht zu viel Speicher.");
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

    private static WorkerException Damaged() => new("Die Datei ist beschädigt oder unvollständig.");
}
