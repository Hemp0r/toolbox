using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImageMagick;
using Toolbox.Worker;

namespace Toolbox.Bilder;

/// <summary>
/// Wandelt genau ein Bild um, verdeckt Stellen darin oder liest seine Metadaten, von der Standardeingabe zur Standardausgabe, und endet. Läuft
/// in einem eigenen Prozess, gestartet über <see cref="ImageConverter"/>. Hier nichts aus Toolbox.Abstractions verwenden.
/// </summary>
internal static partial class Worker
{
    private const int Quality = 90;
    private const int MaxMemory = 450_000_000;

    public const string ConvertTask = "convert";
    public const string MetadataTask = "metadata";
    public const string RedactTask = "redact";

    /// <param name="args">
    /// Was zu tun ist, beim Umwandeln dann Zielformat, ob Metadaten weg sollen, Breite, Höhe (leer heißt egal) und
    /// Anpassen, beim Verdecken Zielformat, Art und Stellen, und was <see cref="WorkerProgram"/> selbst braucht.
    /// </param>
    public static int Main(string[] args)
        => WorkerProgram.Run(args, (own, data, result) =>
        {
            if (own[0] == MetadataTask)
                ReadMetadata(data, result);
            else if (own[0] == RedactTask)
                Redact(
                    data, ImageFormats.FindOutput(own[1])!, Enum.Parse<RedactMode>(own[2]), RedactArea.Parse(own[3])!, result);
            else
                Convert(
                    data, ImageFormats.FindOutput(own[1])!, bool.Parse(own[2]),
                    new ImageSize(Side(own[3]), Side(own[4]), Enum.Parse<Fit>(own[5])), result);
        });

    private static int? Side(string text) => text.Length == 0 ? null : int.Parse(text, CultureInfo.InvariantCulture);

    private static void ReadMetadata(ArraySegment<byte> data, Stream result)
        => Open(data, (image, format, readPixels) =>
        {
            if (MetadataReader.NeedsPixels(format))
                readPixels();
            JsonSerializer.Serialize(result, MetadataReader.Read(image, format, data), JsonSerializerOptions.Web);
        });

    private static void Convert(
        ArraySegment<byte> data, OutputFormat output, bool stripMetadata, ImageSize size, Stream result)
        => Open(data, (image, _, readPixels) =>
        {
            var resize = size.Width is not null || size.Height is not null;
            // Verkleinert zählt erst das Ergebnis, und ob das Bild noch gedreht wird, steht hier nicht fest.
            if (!resize)
                CheckSides(image, output);

            readPixels();
            image.AutoOrient();
            if (resize)
            {
                Resize(image, size);
                CheckSides(image, output);
            }
            Write(image, output, stripMetadata, result);
        });

    /// <summary>
    /// Verdeckt Stellen im aufrechten Bild. Es entsteht eine neue Datei nur aus den Pixeln und dem Farbprofil: Metadaten,
    /// Vorschaubilder und Angehängtes zeigten sonst noch das Original.
    /// </summary>
    private static void Redact(
        ArraySegment<byte> data, OutputFormat output, RedactMode mode, IReadOnlyList<RedactArea> areas, Stream result)
        => Open(data, (image, _, readPixels) =>
        {
            CheckSides(image, output);
            readPixels();
            image.AutoOrient();
            // Die Lage auf einer größeren Fläche, die GIF und PNG nennen können. Die Vorschau zeigt sie auch nicht.
            image.ResetPage();
            ToScreenColors(image);
            Redaction.Apply(image, mode, areas);
            Write(image, output, stripMetadata: true, result);
        });

    private static void Write(MagickImage image, OutputFormat output, bool stripMetadata, Stream result)
    {
        Prepare(image, output, stripMetadata);
        // Was das Lesen übrig lässt, fehlte sonst beim Schreiben.
        WorkerProgram.ReleaseMemory();
        image.Write(result, output.Format);
    }

    /// <summary>Prüft das Bild und überfliegt es nur. Die Pixel liest erst die Aufgabe, wenn sie sie braucht.</summary>
    private static void Open(ArraySegment<byte> data, Action<MagickImage, MagickFormat, Action> work)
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
        ResourceLimits.Memory = MaxMemory;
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
            work(image, format, () =>
            {
                image.Read(data.Array!, 0, (uint)data.Count, settings);
                if (damaged)
                    throw Damaged();
            });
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

    private static void CheckSides(MagickImage image, OutputFormat output)
    {
        if (Math.Max(image.Width, image.Height) > output.MaxSide)
            throw new WorkerException(
                $"Für dieses Zielformat ist das Bild zu lang ({image.Width} × {image.Height}). "
                + $"Erlaubt sind {output.MaxSide} Pixel je Seite; mit PNG geht es.");
    }

    private static void Resize(MagickImage image, ImageSize size)
    {
        var (width, height) = ((int)image.Width, (int)image.Height);
        var (cutWidth, cutHeight) = size.CutFor(width, height);
        var (newWidth, newHeight) = size.For(width, height);
        if ((cutWidth, cutHeight) != (width, height))
        {
            // Sonst zählte die Lage auf einer größeren Fläche mit, die GIF und PNG nennen können.
            image.ResetPage();
            image.Crop((uint)cutWidth, (uint)cutHeight, Gravity.Center);
            image.ResetPage();
        }
        if ((newWidth, newHeight) != (cutWidth, cutHeight))
        {
            // Mit einer Farbpalette hielte ImageMagick beim Verkleinern noch eine Kopie mehr.
            image.ClassType = ClassType.Direct;
            var target = new MagickGeometry((uint)newWidth, (uint)newHeight) { IgnoreAspectRatio = true };
            // "Resize" hält Bild, Zwischenschritt und Ergebnis zugleich. Zu viel ist das nur bei sehr großen Bildern, die
            // fast so groß bleiben, und dafür ist der sparsame Weg ohne Zwischenschritt gut genug.
            var pixels = (long)cutWidth * cutHeight + (long)newWidth * cutHeight + (long)newWidth * newHeight;
            if (pixels * image.ChannelCount < MaxMemory)
                image.Resize(target);
            else
                image.InterpolativeResize(target, PixelInterpolateMethod.Catrom);
        }
        RenameSize(image);
    }

    /// <summary>In den Metadaten steht sonst noch die alte Größe, und manche Programme zeigen diese an.</summary>
    private static void RenameSize(MagickImage image)
    {
        if (image.GetExifProfile() is { } exif)
        {
            foreach (var (tag, side) in new[]
            {
                (ExifTag.PixelXDimension, image.Width), (ExifTag.PixelYDimension, image.Height),
                (ExifTag.ImageWidth, image.Width), (ExifTag.ImageLength, image.Height),
            })
                if (exif.GetValue(tag) is not null)
                    exif.SetValue(tag, new Number(side));
            image.SetProfile(exif);
        }
        ReplaceInXmp(image, text => XmpHeight().Replace(
            XmpWidth().Replace(text, $"${{before}}{image.Width}"), $"${{before}}{image.Height}"));
    }

    private static void Prepare(MagickImage image, OutputFormat output, bool stripMetadata)
    {
        ToScreenColors(image);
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
        {
            // Für PNG ist "Quality" die Kompression: 75 ist der übliche Weg, 90 nur langsamer.
            image.Quality = 75;
            // Bei bis zu 256 Farben baut ImageMagick eine Farbtabelle und hält dafür drei Kopien, zwei davon mit einem
            // Byte mehr je Pixel. Passt das nicht, geht es ohne Tabelle; Graustufen kommen nie so weit.
            if ((long)image.Width * image.Height * (3 * image.ChannelCount + 2) > MaxMemory)
            {
                // Eine Farbtabelle aus der Vorlage hielte noch einen Kanal mehr.
                image.ClassType = ClassType.Direct;
                image.Settings.SetDefine(MagickFormat.Png, "color-type", image.HasAlpha ? "6" : "2");
            }
        }
    }

    /// <summary>Druckfarben zeigt kaum ein Programm richtig an, und PNG und WebP kennen sie gar nicht.</summary>
    private static void ToScreenColors(MagickImage image)
    {
        if (image.ColorSpace == ColorSpace.CMYK)
            image.TransformColorSpace(ColorProfiles.USWebCoatedSWOP, ColorProfiles.SRGB);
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
        ReplaceInXmp(image, text => XmpOrientation().Replace(text, "${before}1"));
    }

    private static void ReplaceInXmp(MagickImage image, Func<string, string> replace)
    {
        if (image.GetXmpProfile()?.ToByteArray() is not { } xmp)
            return;
        var text = Encoding.UTF8.GetString(xmp);
        var changed = replace(text);
        if (changed != text)
            image.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(changed)));
    }

    [GeneratedRegex("""(?<before>tiff:Orientation(?:\s*=\s*["']|>\s*))[2-8]""")]
    private static partial Regex XmpOrientation();

    [GeneratedRegex("""(?<before>(?:tiff:ImageWidth|exif:PixelXDimension)(?:\s*=\s*["']|>\s*))\d+""")]
    private static partial Regex XmpWidth();

    [GeneratedRegex("""(?<before>(?:tiff:ImageLength|exif:PixelYDimension)(?:\s*=\s*["']|>\s*))\d+""")]
    private static partial Regex XmpHeight();

    private static WorkerException Damaged() => new("Die Datei ist beschädigt oder unvollständig.");
}
