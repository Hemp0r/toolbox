using System.Buffers.Binary;
using ImageMagick;

namespace Toolbox.Bilder;

/// <param name="MaxSide">So viele Pixel darf eine Seite in diesem Format höchstens haben.</param>
internal sealed record OutputFormat(string Name, MagickFormat Format, string MediaType, int MaxSide);

/// <summary>Erkennt Formate am Inhalt. ImageMagick selbst raten zu lassen, öffnete auch SVG, PDF und Skripte.</summary>
internal static class ImageFormats
{
    private const int DngVersionTag = 0xC612;

    private static readonly OutputFormat[] Outputs =
    [
        new("jpeg", MagickFormat.Jpeg, "image/jpeg", 65_500),
        new("png", MagickFormat.Png, "image/png", int.MaxValue),
        new("webp", MagickFormat.WebP, "image/webp", 16_383),
    ];

    public static readonly string[] InputNames = ["HEIC/HEIF", "JPEG", "PNG", "WebP", "AVIF", "TIFF", "GIF", "BMP"];

    public static readonly string[] OutputNames = [.. Outputs.Select(o => o.Name)];

    /// <returns>null, wenn es dieses Zielformat nicht gibt.</returns>
    public static OutputFormat? FindOutput(string? name)
        => Outputs.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <returns>null, wenn der Inhalt zu keinem erlaubten Format passt.</returns>
    public static MagickFormat? Detect(ReadOnlySpan<byte> data) => data switch
    {
        [0xFF, 0xD8, 0xFF, ..] => MagickFormat.Jpeg,
        [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, ..] => MagickFormat.Png,
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..] => MagickFormat.Gif,
        [(byte)'I', (byte)'I', 42, 0, ..] or [(byte)'M', (byte)'M', 0, 42, ..] => IsRaw(data) ? null : MagickFormat.Tiff,
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..]
            => MagickFormat.WebP,
        // Ab Byte 14 steht die Größe des zweiten Kopfes; zwei Buchstaben allein wären auch normaler Text.
        [(byte)'B', (byte)'M', _, _, _, _, _, _, _, _, _, _, _, _, >= 12 and <= 124, 0, 0, 0, ..] => MagickFormat.Bmp,
        [_, _, _, _, (byte)'f', (byte)'t', (byte)'y', (byte)'p', ..] => DetectHeif(data),
        _ => null,
    };

    private static MagickFormat? DetectHeif(ReadOnlySpan<byte> data)
    {
        var end = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data), (uint)data.Length);
        MagickFormat? found = null;
        // Zuerst der Haupttyp, nach vier Byte Version dann alle, zu denen die Datei auch noch passt.
        for (var at = 8; at + 4 <= end; at += at == 8 ? 8 : 4)
        {
            var brand = data.Slice(at, 4);
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
                return MagickFormat.Avif;
            if (brand.StartsWith("hei"u8) || brand.StartsWith("hev"u8)
                || brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8))
                found = MagickFormat.Heic;
        }
        return found;
    }

    /// <summary>RAW-Fotos (DNG) sind auch TIFF, das erste Bild darin ist aber nur eine kleine Vorschau.</summary>
    private static bool IsRaw(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            return false;
        var little = data[0] == 'I';
        var directory = Read32(data[4..], little);
        if (directory > data.Length - 2)
            return false;
        var entries = data[(int)directory..];
        var count = Read16(entries, little);
        for (var i = 0; i < count && 2 + (i + 1) * 12 <= entries.Length; i++)
            if (Read16(entries[(2 + i * 12)..], little) == DngVersionTag)
                return true;
        return false;
    }

    private static ushort Read16(ReadOnlySpan<byte> data, bool little) => little
        ? BinaryPrimitives.ReadUInt16LittleEndian(data)
        : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint Read32(ReadOnlySpan<byte> data, bool little) => little
        ? BinaryPrimitives.ReadUInt32LittleEndian(data)
        : BinaryPrimitives.ReadUInt32BigEndian(data);
}
