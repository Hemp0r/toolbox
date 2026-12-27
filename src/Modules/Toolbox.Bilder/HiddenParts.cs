using System.Buffers.Binary;
using System.Text;
using ImageMagick;

namespace Toolbox.Bilder;

/// <summary>
/// Was in einer Datei neben dem ersten Bild steckt, ohne dass ImageMagick es nennt: Daten hinter dem Ende, etwa das Video
/// eines Bewegtfotos, alte Vorschaubilder und weitere Bilder. Es geht nur darum, dass es da ist, nicht was es zeigt.
/// </summary>
internal static class HiddenParts
{
    private const int MaxPictures = 10_000;

    /// <returns>Name und Größe in Byte. Auffüllung aus lauter Nullen zählt nicht.</returns>
    public static IEnumerable<(string Name, int Length)> Find(MagickFormat format, ArraySegment<byte> data)
    {
        var end = data.Count;
        switch (format)
        {
            case MagickFormat.Jpeg:
                foreach (var (marker, content) in Jpeg(data))
                    if (marker == 0xD9)
                        end = End(data, content);
                    else if (marker == 0xE0 && content.AsSpan().StartsWith("JFXX\0"u8))
                        yield return ("JFXX", content.Count);
                    // Mehr als 14 Byte hat der Abschnitt nur mit einer Vorschau.
                    else if (marker == 0xE0 && content.AsSpan().StartsWith("JFIF\0"u8))
                    {
                        if (content.Count > 14)
                            yield return ("JFIF", content.Count - 14);
                    }
                    else if (marker is 0xE0 or 0xE2 or 0xED or 0xEE && !IsRead(marker, content))
                        yield return ($"APP{marker - 0xE0}", content.Count);
                break;
            case MagickFormat.Png:
                foreach (var (type, content) in FileParts.Png(data))
                    if (type == "IEND")
                        // Dahinter steht noch die Prüfsumme.
                        end = End(data, content) + 4;
                break;
            case MagickFormat.Gif:
                foreach (var (_, content) in FileParts.Gif(data))
                    end = End(data, content) + 1;
                if (end < data.Count && data[end] == 0x3B)
                    end++;
                break;
            case MagickFormat.WebP:
                end = (int)Math.Min(8L + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)), data.Count);
                var flags = data.Count > 20 && data.AsSpan(12).StartsWith("VP8X"u8) ? data[20] : 0;
                foreach (var (type, size) in WebP(data[..end]))
                    // EXIF und XMP liest ImageMagick nur, wenn der Kopf sie ankündigt.
                    if (type is not ("VP8 " or "VP8L" or "VP8X" or "ALPH" or "ANIM" or "ANMF" or "ICCP")
                        && !(type == "EXIF" && (flags & 8) != 0) && !(type == "XMP " && (flags & 4) != 0))
                        yield return ($"WEBP:{type.Trim()}", size);
                break;
            case MagickFormat.Heic or MagickFormat.Avif:
                end = 0;
                var pixels = false;
                foreach (var (type, box) in HeifFile.Boxes(data))
                {
                    end = End(data, box);
                    // Ein zweiter Block mit Bilddaten ist unüblich, und Lücken sollten leer sein.
                    var known = type is "ftyp" or "meta" || type == "mdat" && !pixels
                        || type is "mdat" or "free" or "skip" && box.AsSpan(8).IndexOfAnyExcept((byte)0) < 0;
                    pixels |= type == "mdat";
                    if (!known)
                        yield return ($"{format.ToString().ToUpperInvariant()}:{type}", box.Count);
                }
                break;
        }
        if (end < data.Count && data.AsSpan(end).TrimEnd((byte)0).Length is > 0 and var length)
            yield return (T($"Behind the picture").ToString(), length);
    }

    /// <summary>Wie viele Bilder außer dem ersten in der Datei stehen, soweit das Format mehrere kennt.</summary>
    public static int CountMorePictures(MagickFormat format, ArraySegment<byte> data) => Math.Max(0, format switch
    {
        MagickFormat.Tiff => CountTiff(data),
        MagickFormat.Gif => FileParts.Gif(data).Count(part => part.Name == FileParts.GifPicture),
        MagickFormat.WebP => WebP(data).Count(chunk => chunk.Type == "ANMF"),
        MagickFormat.Png => FileParts.Png(data).Where(part => part.Type == "acTL" && part.Content.Count >= 4)
            .Select(part => BinaryPrimitives.ReadInt32BigEndian(part.Content)).FirstOrDefault(),
        MagickFormat.Heic or MagickFormat.Avif => HeifFile.ReadDirectory(data).Pictures,
        _ => 1,
    } - 1);

    /// <summary>Ob ein Video oder eine Bildfolge darin steckt.</summary>
    public static bool HasFilm(MagickFormat format, ArraySegment<byte> data)
        => format is MagickFormat.Heic or MagickFormat.Avif && HeifFile.Boxes(data).Any(box => box.Type == "moov");

    /// <summary>Farbprofil und Photoshop liest ImageMagick, und der kurze Abschnitt von Adobe nennt nur die Farben.</summary>
    private static bool IsRead(byte marker, ArraySegment<byte> content) => marker switch
    {
        0xE2 => content.AsSpan().StartsWith("ICC_PROFILE\0"u8),
        0xED => content.AsSpan().StartsWith("Photoshop 3.0\0"u8),
        0xEE => content.AsSpan().StartsWith("Adobe"u8) && content.Count <= 12,
        _ => false,
    };

    private static int End(ArraySegment<byte> data, ArraySegment<byte> part) => part.Offset - data.Offset + part.Count;

    /// <summary>
    /// Je Abschnitt seine Kennung und der Inhalt, bis zum Ende des Bildes. Eine Vorschau in EXIF hat ein eigenes Ende, das
    /// hier nicht zählt, und progressive Bilder haben mehrere Abschnitte mit Bilddaten.
    /// </summary>
    private static IEnumerable<(byte Marker, ArraySegment<byte> Content)> Jpeg(ArraySegment<byte> data)
    {
        for (var at = 2; at + 1 < data.Count;)
        {
            // Zwischen den Abschnitten darf Auffüllung stehen, und hinter dem Kopf eines Scans stehen seine Bilddaten.
            // Darin folgt auf FF immer eine Null oder eine der acht Marken für den Neustart.
            if (data[at] != 0xFF || data[at + 1] is 0x00 or 0x01 or 0xFF or (>= 0xD0 and <= 0xD8))
            {
                at++;
                continue;
            }
            var marker = data[at + 1];
            at += 2;
            if (marker == 0xD9)
            {
                yield return (marker, data.Slice(at, 0));
                yield break;
            }
            if (at + 2 > data.Count)
                yield break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            if (length < 2 || at + length > data.Count)
                yield break;
            yield return (marker, data.Slice(at + 2, length - 2));
            at += length;
        }
    }

    private static IEnumerable<(string Type, int Length)> WebP(ArraySegment<byte> data)
    {
        for (var at = 12L; at + 8 <= data.Count;)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at + 4));
            yield return (Encoding.Latin1.GetString(data.AsSpan((int)at, 4)), (int)Math.Min(length, data.Count - at - 8));
            at += 8L + length + (length & 1);
        }
    }

    private static int CountTiff(ArraySegment<byte> data)
    {
        var little = data[0] == 'I';
        var seen = new HashSet<uint>();
        var extra = 0;
        for (var at = Read32(4); at != 0 && at + 2L <= data.Count && seen.Count + extra < MaxPictures && seen.Add(at);)
        {
            var entries = Read16(at);
            var next = at + 2L + entries * 12L;
            if (next + 4 > data.Count)
                break;
            for (var entry = at + 2L; entry < next && extra < MaxPictures; entry += 12)
                // Verzeichnisse mit weiteren Fassungen desselben Bildes
                if (Read16(entry) == 330)
                    extra += (int)Math.Min(Read32(entry + 4), MaxPictures);
            at = Read32(next);
        }
        return Math.Min(seen.Count + extra, MaxPictures + 1);

        ushort Read16(long at) => little
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)at))
            : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)at));
        uint Read32(long at) => at + 4 > data.Count ? 0 : little
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at))
            : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at));
    }
}
