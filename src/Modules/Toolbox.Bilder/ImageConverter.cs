using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;
using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

internal sealed record ConvertedImage(ChunkedBuffer Content, string MediaType) : IDisposable
{
    public void Dispose() => Content.Dispose();
}

/// <summary>Die Regeln fürs Umwandeln. Ein Bild gibt es nur im Arbeitsspeicher und nur für die Dauer der Anfrage.</summary>
internal sealed partial class ImageConverter : IDisposable
{
    public const int MaxBytes = 30_000_000;
    public const int MaxPixels = 50_000_000;

    private const int Quality = 90;

    // Ein Bild mit 48 Megapixeln braucht allein rund 500 MB, der Container hat 768 MB. Deshalb immer nur eines,
    // vom Lesen der Anfrage bis zum Ende der Antwort: auch wartende Bilder lägen sonst schon im Speicher.
    private readonly SemaphoreSlim _turn = new(1);

    public ImageConverter()
    {
        // Lieber ein Bild ablehnen als den Container beenden. Auslagern ginge nur nach /tmp, und das ist auch
        // Arbeitsspeicher und zu klein.
        ResourceLimits.Memory = 450_000_000;
        ResourceLimits.Disk = 0;
        ResourceLimits.Area = MaxPixels * 2UL;
        ResourceLimits.Thread = (ulong)Math.Clamp(Environment.ProcessorCount, 1, 4);
    }

    public void Dispose() => _turn.Dispose();

    /// <summary>Wartet, bis dieses Bild an der Reihe ist. Das nächste kommt erst nach <c>Dispose</c>.</summary>
    public async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        return new Turn(_turn);
    }

    /// <param name="length">Die angekündigte Größe, falls bekannt.</param>
    public async Task<ConvertedImage> ConvertAsync(
        Stream body, long? length, string? to, bool stripMetadata, CancellationToken ct)
    {
        var output = ImageFormats.FindOutput(to) ?? throw new RejectedException(
            $"Das Zielformat fehlt oder ist unbekannt. Möglich sind: {string.Join(", ", ImageFormats.OutputNames)}.",
            field: "to");
        if (length > MaxBytes)
            throw TooLarge();

        var data = await ReadAsync(body, ct);
        // Rechnet sekundenlang, das gehört nicht auf den Thread der Anfrage.
        return await Task.Run(() => Convert(data, output, stripMetadata, ct), ct);
    }

    private static async Task<byte[]> ReadAsync(Stream body, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
                throw TooLarge();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static ConvertedImage Convert(byte[] data, OutputFormat output, bool stripMetadata, CancellationToken ct)
    {
        if (data.Length == 0)
            throw new RejectedException("Die Datei ist leer.");
        if (ImageFormats.Detect(data) is not { } format)
            throw new RejectedException(
                $"Dieses Format geht nicht. Möglich sind: {string.Join(", ", ImageFormats.InputNames)}.",
                StatusCodes.Status415UnsupportedMediaType);
        if (format is MagickFormat.Heic or MagickFormat.Avif && !HeifFile.IsComplete(data))
            throw Damaged();

        ChunkedBuffer? content = null;
        try
        {
            var settings = new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = 1 };
            using var image = new MagickImage();
            // Abgeschnittene Bilder meldet ImageMagick teils nur als Warnung und füllt den Rest grau auf.
            var damaged = false;
            image.Warning += (_, e) => damaged |= e.Exception is MagickCorruptImageWarningException;

            image.Ping(data, settings);
            if ((long)image.Width * image.Height > MaxPixels)
                throw new RejectedException(
                    $"Das Bild hat zu viele Pixel ({image.Width} × {image.Height}). Erlaubt sind 50 Megapixel.");
            if (Math.Max(image.Width, image.Height) > output.MaxSide)
                throw new RejectedException(
                    $"Für dieses Zielformat ist das Bild zu lang ({image.Width} × {image.Height}). "
                    + $"Erlaubt sind {output.MaxSide} Pixel je Seite; mit PNG geht es.");
            ct.ThrowIfCancellationRequested();

            image.Read(data, settings);
            if (damaged)
                throw Damaged();
            ct.ThrowIfCancellationRequested();

            Prepare(image, output, stripMetadata);
            content = new ChunkedBuffer();
            image.Write(content, output.Format);
            return new ConvertedImage(content, output.MediaType);
        }
        catch (MagickResourceLimitErrorException)
        {
            content?.Dispose();
            throw new RejectedException("Das Bild braucht zu viel Speicher.");
        }
        catch (MagickException)
        {
            content?.Dispose();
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

    private static RejectedException TooLarge() => new(
        "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.", StatusCodes.Status413PayloadTooLarge);

    private static RejectedException Damaged() => new("Die Datei ist beschädigt oder unvollständig.");

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                turn.Release();
        }
    }
}
